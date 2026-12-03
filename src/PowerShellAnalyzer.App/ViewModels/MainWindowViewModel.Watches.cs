using Avalonia.Threading;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    internal event Action<RunspaceTabViewModel, DebuggerWatchEntryViewModel, bool>? WatchEditRequested;

    internal readonly record struct WatchContext(
        long Version, DebuggerWatchEvaluationSource Source, int FrameIndex, string FrameDisplay, long StopId)
    {
        public static WatchContext Capture(RunspaceTabViewModel runspace) => runspace.IsDebuggerStopped
            ? new(runspace.WatchContextVersion, DebuggerWatchEvaluationSource.DebuggerFrame,
                GetSelectedDebuggerFrameIndex(runspace), runspace.SelectedCallStackFrame?.Summary ?? "Frame 0",
                runspace.CurrentDebuggerStop?.StopId ?? 0)
            : new(runspace.WatchContextVersion, DebuggerWatchEvaluationSource.LiveRunspace, -1, "Live runspace", 0);

        public bool IsCurrent(RunspaceTabViewModel runspace) =>
            Version == runspace.WatchContextVersion && !runspace.IsWatchResumePending &&
            (Source != DebuggerWatchEvaluationSource.DebuggerFrame ||
                (runspace.IsDebuggerStopped && (runspace.CurrentDebuggerStop?.StopId ?? 0) == StopId));
    }

    private readonly record struct WatchRequest(DebuggerWatchEntryViewModel Entry, string Expression, long Version)
    {
        public static WatchRequest Claim(DebuggerWatchEntryViewModel entry) =>
            new(entry, entry.Expression, ++entry.WatchRequestVersion);

        public bool IsCurrent(RunspaceTabViewModel runspace) =>
            Entry.IsEnabled && Version == Entry.WatchRequestVersion && runspace.WatchEntries.Contains(Entry);
    }

    private void InvalidateWatchContext(RunspaceTabViewModel runspace, bool keepUpdatedInspector = false)
    {
        if (!keepUpdatedInspector && (runspace.IsDebuggerStopped || runspace.InspectedTarget?.DebuggerScope is not null))
        {
            InvalidateInspectorSnapshot(runspace);
        }
        runspace.WatchContextVersion++;
        runspace.InvalidateDebuggerCommandContext();
        if (QuickWatch is { } quickWatch && ReferenceEquals(quickWatch.Runspace, runspace))
        {
            DismissQuickWatch(quickWatch);
        }

        foreach (var entry in runspace.WatchEntries)
        {
            if (entry.EvaluationState == DebuggerWatchEvaluationState.Evaluating)
            {
                DeferWatchEvaluation(runspace, entry);
            }
        }
    }

    private static void DeferWatchEvaluation(RunspaceTabViewModel runspace, DebuggerWatchEntryViewModel entry, bool retainCapture = false)
    {
        if (retainCapture ? entry.RestoreLastCapture() : entry.RestorePinnedCapture())
        {
            entry.CanEvaluateInDebugger = entry.IsEnabled && runspace.IsDebuggerStopped;
            entry.CanEvaluateInRunspace = entry.IsEnabled && !runspace.IsDebuggerStopped;
            entry.EvaluationState = DebuggerWatchEvaluationState.Deferred;
            entry.Status = "Deferred";
        }
        else
        {
            SetDeferredWatchValue(runspace, entry);
        }
    }

    internal void SetWatchEnabled(RunspaceTabViewModel runspace, DebuggerWatchEntryViewModel entry, bool enabled)
    {
        if (_isDisposing || !ReferenceEquals(SelectedRunspace, runspace) || runspace.IsWatchResumePending ||
            !runspace.WatchEntries.Contains(entry) || entry.IsEnabled == enabled)
        {
            return;
        }

        entry.IsEnabled = enabled;
        DeferWatchEvaluation(runspace, entry, retainCapture: true);
        if (!enabled)
        {
            // Retire work still waiting on the runspace without stopping its pipeline or debugger.
            foreach (var evaluation in entry.ActiveWatchEvaluations.ToArray())
            {
                evaluation.Cancel();
            }
        }

        if (ReferenceEquals(runspace.SelectedWatchEntry, entry) &&
            runspace.SelectedInspectorTarget is { SourceKind: "Watch" } inspected && inspected.DetailText == entry.Expression)
        {
            UpdateInspectorFromWatchEntry(runspace);
        }
        SetWatchStatus(runspace, $"Watch {(enabled ? "enabled" : "disabled")}: {entry.Expression}");
        EvaluateWatchNowCommand.NotifyCanExecuteChanged();
        RefreshWatchEntryCommand.NotifyCanExecuteChanged();
        InvalidateDebuggerDataTips(runspace);
    }

    private void OnWatchFrameChanged(RunspaceTabViewModel runspace)
    {
        if (runspace.IsDebuggerStopped && !runspace.IsApplyingDebuggerStop && !runspace.IsWatchResumePending)
        {
            InvalidateWatchContext(runspace);
            _ = RefreshSelectedDebuggerFrameAsync(runspace, DebuggerWatchEvaluationMode.Automatic);
        }
    }

    private async Task<bool> LeaveWatchDebuggerStopAsync(
        RunspaceTabViewModel runspace, Func<Task<bool>> resume, DebugStopInfo expectedStop, Func<bool>? admit = null)
    {
        bool MatchesExpectedStop() => MatchesDebuggerStop(runspace.CurrentDebuggerStop, expectedStop);

        // The session can still return a queued reply before its Resumed event reaches the UI.
        var version = await Dispatcher.UIThread.InvokeAsync<long?>(() =>
        {
            if (!runspace.IsDebuggerStopped || runspace.IsWatchResumePending || runspace.IsPausedWatchActive || !MatchesExpectedStop() ||
                admit?.Invoke() == false)
            {
                return null;
            }

            runspace.IsWatchResumePending = true;
            InvalidateWatchContext(runspace);
            InvalidateCommandSuggestions(runspace);
            OnPropertyChanged(nameof(CanOpenQuickWatch));
            return runspace.WatchContextVersion;
        });

        if (version is null)
        {
            return false;
        }

        var resumed = false;
        try
        {
            resumed = await resume().ConfigureAwait(false);
        }
        finally
        {
            if (!resumed && version is { } pendingVersion)
            {
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    if (runspace.WatchContextVersion == pendingVersion && MatchesExpectedStop())
                    {
                        runspace.IsWatchResumePending = false;
                        UpdateInspectorFromTarget(runspace);
                        OnPropertyChanged(nameof(CanOpenQuickWatch));
                    }
                });
            }
        }
        return resumed;
    }

    private RunspaceTabViewModel? GetLocalWatchOwner(DebuggerVariableViewModel? local) =>
        local is not null && !string.IsNullOrWhiteSpace(local.Name) && !local.Name.Any(static c => c == ':' || char.IsControl(c)) &&
        SelectedRunspace is { IsDebuggerStopped: true, IsApplyingDebuggerStop: false, IsWatchResumePending: false,
            IsApplyingDebuggerLocalProjection: false, PendingDebuggerCommand: null,
            CurrentDebuggerStop: { StopId: > 0, IsAttachedRunspace: false },
            SelectedCallStackFrame: { IsHostInfrastructure: false } frame } runspace &&
        ReferenceEquals(runspace.SelectedDebuggerLocal, local) && runspace.DebuggerLocalRows.Contains(local) &&
        frame.FrameInfo.Locals.Any(variable => ReferenceEquals(variable, local.VariableInfo)) ? runspace : null;

    private void AddLocalToWatch(DebuggerVariableViewModel? local)
    {
        if (local is null || GetLocalWatchOwner(local) is not { } runspace)
        {
            return;
        }

        var name = local.Name;
        runspace.IsDebuggerWatchExpanded = true;
        // Quote a literal variable name, never a provider or scoped variable path.
        var braced = "${" + name.Replace("`", "``").Replace("{", "`{").Replace("}", "`}") + "}";
        var expression = name.All(static c => char.IsLetterOrDigit(c) || c == '_') ? "$" + name : braced;
        var entry = runspace.WatchEntries.FirstOrDefault(watch =>
            string.Equals(watch.Expression, expression, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(watch.Expression, braced, StringComparison.OrdinalIgnoreCase));
        if (entry is not null)
        {
            if (runspace.EditingWatchEntry is null)
            {
                runspace.SelectWatchIfShown(entry);
            }
            SetWatchStatus(runspace, $"Already watching {entry.Expression}.");
            return;
        }

        var context = WatchContext.Capture(runspace);
        entry = CreateCapturedWatch(runspace, expression, local.TypeName,
            local.VariableInfo.IsTypeOnly ? $"<{local.TypeName}>" : local.DisplayValue, context, recordValue: !local.VariableInfo.IsTypeOnly);
        runspace.WatchEntries.Add(entry);
        if (runspace.EditingWatchEntry is null)
        {
            runspace.SelectWatchIfShown(entry);
        }
        SetWatchStatus(runspace, $"Added {expression} to Watch from Locals.");
    }

    private static DebuggerWatchEntryViewModel CreateCapturedWatch(RunspaceTabViewModel runspace, string expression,
        string typeName, string value, WatchContext context, bool recordValue = true)
    {
        // Seed with display text only. The ordinary Watch refresh owns all later reads.
        var entry = new DebuggerWatchEntryViewModel(expression)
        {
            EvaluationState = DebuggerWatchEvaluationState.Ready,
            EvaluationSource = context.Source,
            Status = "Ready",
            TypeName = typeName,
            DisplayValue = value,
            FrameDisplay = context.FrameDisplay,
            LastUpdatedFrame = context.FrameDisplay,
            LastUpdatedFrameIndex = context.FrameIndex,
            CanEvaluateInDebugger = true,
            CanEvaluateInRunspace = false
        };
        entry.RememberCapture();
        if (recordValue) RecordWatchCapture(runspace, entry, context, "Captured");
        return entry;
    }

    private Task EvaluateWatchExpressionAsync() =>
        Dispatcher.UIThread.InvokeAsync(() => EvaluateWatchInputAsync(evaluateLive: false));

    private Task EvaluateWatchExpressionNowAsync() =>
        Dispatcher.UIThread.InvokeAsync(() => EvaluateWatchInputAsync(evaluateLive: true));

    private Task EvaluateWatchInputAsync(bool evaluateLive)
    {
        var runspace = SelectedRunspace;
        if (runspace is null || runspace.IsWatchResumePending || runspace.IsPausedWatchActive || runspace.PendingDebuggerCommand is not null ||
            (evaluateLive && runspace.IsDebuggerStopped))
        {
            return Task.CompletedTask;
        }

        var expression = runspace.WatchExpressionInput.Trim();
        if (string.IsNullOrWhiteSpace(expression))
        {
            return evaluateLive && runspace.EditingWatchEntry is null && runspace.SelectedVisibleWatchEntry is { } selected
                ? RefreshWatchEntryAsync(selected)
                : Task.CompletedTask;
        }

        var entry = FindWatchEntryForInput(runspace, expression) ?? new DebuggerWatchEntryViewModel(expression);
        if (evaluateLive && !entry.IsEnabled)
        {
            return Task.CompletedTask;
        }
        ClearWatchDraft(runspace);
        if (!entry.IsEnabled)
        {
            ApplyDeferredWatchState(runspace, entry, expression);
            SetWatchStatus(runspace, $"Saved disabled watch: {expression}");
            return Task.CompletedTask;
        }
        if (!runspace.IsDebuggerStopped && !evaluateLive)
        {
            ApplyDeferredWatchState(runspace, entry, expression);
            SetWatchStatus(runspace, $"Watch added and deferred: {expression}");
            return Task.CompletedTask;
        }

        var context = WatchContext.Capture(runspace);
        entry.Expression = expression;
        if (!runspace.WatchEntries.Contains(entry))
        {
            runspace.WatchEntries.Add(entry);
        }

        SyncPinnedWatchEntries(runspace);
        var status = runspace.IsDebuggerStopped ? "Watch evaluated in frame" : "Watch evaluated in runspace";
        return EvaluateWatchRequestAsync(runspace, context, WatchRequest.Claim(entry), DebuggerWatchEvaluationMode.Explicit, status);
    }

    private Task RefreshWatchEntryAsync(DebuggerWatchEntryViewModel? entry) =>
        Dispatcher.UIThread.InvokeAsync(() =>
        {
            var runspace = SelectedRunspace;
            if (runspace is null || entry is not { IsEnabled: true } || !CanRefreshWatchEntry(entry))
            {
                return Task.CompletedTask;
            }

            var status = runspace.IsDebuggerStopped ? "Watch refreshed in frame" : "Watch evaluated in runspace";
            return EvaluateWatchRequestAsync(runspace, WatchContext.Capture(runspace), WatchRequest.Claim(entry),
                DebuggerWatchEvaluationMode.Explicit, status);
        });

    private bool CanRefreshWatchEntry(DebuggerWatchEntryViewModel? entry) =>
        !_isDisposing && entry is { IsEnabled: true } && SelectedRunspace is
            { IsWatchResumePending: false, IsPausedWatchActive: false, PendingDebuggerCommand: null } runspace &&
        runspace.WatchEntries.Contains(entry);

    private Task RefreshSelectedDebuggerFrameAsync() =>
        Dispatcher.UIThread.InvokeAsync(() => SelectedRunspace is { } runspace
            ? RefreshSelectedDebuggerFrameAsync(runspace, DebuggerWatchEvaluationMode.Explicit)
            : Task.CompletedTask);

    private Task RefreshSelectedDebuggerFrameAsync(RunspaceTabViewModel runspace, DebuggerWatchEvaluationMode mode)
    {
        if (!runspace.IsDebuggerStopped || runspace.IsWatchResumePending ||
            mode == DebuggerWatchEvaluationMode.Explicit && (runspace.IsPausedWatchActive || runspace.PendingDebuggerCommand is not null))
        {
            return Task.CompletedTask;
        }

        var context = WatchContext.Capture(runspace);
        PopulateDebuggerLocals(runspace, runspace.SelectedCallStackFrame?.FrameInfo.Locals ?? []);
        return RefreshWatchEntriesAsync(runspace, context, mode);
    }

    private async Task RefreshWatchEntriesAsync(RunspaceTabViewModel runspace, WatchContext context, DebuggerWatchEvaluationMode mode)
    {
        if (!context.IsCurrent(runspace))
        {
            return;
        }

        // Claim the entire batch before awaiting so a later edit or explicit refresh wins
        // even for rows this batch has not yet reached.
        var requests = runspace.WatchEntries.Where(static entry => entry.IsEnabled).Select(WatchRequest.Claim).ToArray();
        foreach (var request in requests)
        {
            if (!context.IsCurrent(runspace))
            {
                return;
            }

            if (await EvaluateWatchRequestAsync(runspace, context, request, mode))
            {
                return;
            }
        }
    }

    private async Task<bool> EvaluateWatchRequestAsync(
        RunspaceTabViewModel runspace, WatchContext context, WatchRequest request,
        DebuggerWatchEvaluationMode mode, string? status = null)
    {
        // Request identity, collection membership, and result application stay on the UI thread.
        if (!context.IsCurrent(runspace) || !request.IsCurrent(runspace) ||
            mode == DebuggerWatchEvaluationMode.Explicit && (runspace.IsPausedWatchActive || runspace.PendingDebuggerCommand is not null))
        {
            return false;
        }

        ApplyWatchEvaluationState(runspace, request.Entry, context);
        if (mode == DebuggerWatchEvaluationMode.Explicit && runspace.EditingWatchEntry is null)
        {
            runspace.SelectWatchIfShown(request.Entry);
        }
        if (!context.IsCurrent(runspace) || !request.IsCurrent(runspace) ||
            mode == DebuggerWatchEvaluationMode.Explicit && (runspace.IsPausedWatchActive || runspace.PendingDebuggerCommand is not null))
        {
            return false;
        }

        var inDebugger = context.Source == DebuggerWatchEvaluationSource.DebuggerFrame;
        DebuggerWatchResult? result;
        using var cancellation = new CancellationTokenSource();
        request.Entry.ActiveWatchEvaluations.Add(cancellation);
        try
        {
            if (inDebugger)
            {
                if (mode == DebuggerWatchEvaluationMode.Explicit)
                {
                    result = await EvaluateExplicitPausedWatchAsync(runspace, context, request.Expression, cancellation.Token);
                }
                else
                {
                    result = await runspace.Session.TryEvaluatePausedWatchAsync(context.StopId, request.Expression, context.FrameIndex,
                        mode, cancellation.Token);
                }
            }
            else
            {
                var summary = await runspace.Session.ExecuteWatchExpressionAsync(request.Expression, cancellation.Token);
                result = new DebuggerWatchResult(summary.OutputObjects, summary.Errors);
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            return false;
        }
        catch (InvalidOperationException exception) when (inDebugger)
        {
            // A resumed session can reject a queued command before the UI processes the event.
            result = new DebuggerWatchResult([], [exception.Message]);
        }
        finally
        {
            request.Entry.ActiveWatchEvaluations.Remove(cancellation);
        }

        if (!context.IsCurrent(runspace) || !request.IsCurrent(runspace))
        {
            return result?.WasCanceled == true;
        }

        if (result is null)
        {
            DeferWatchEvaluation(runspace, request.Entry);
            return false;
        }

        if (!inDebugger && result.Errors.Count == 0)
        {
            result = result with { DisplayValue = string.Join(", ", result.OutputObjects.Select(_objectDisplayTextService.DescribeIdentity)) };
        }

        ApplyWatchResult(runspace, request.Entry, result, context, mode);
        if (ReferenceEquals(runspace.SelectedWatchEntry, request.Entry) &&
            runspace.SelectedInspectorTarget is { SourceKind: "Watch" } inspected &&
            inspected.DetailText == request.Expression)
        {
            UpdateInspectorFromWatchEntry(runspace);
        }
        if (result.WasCanceled)
        {
            SetWatchStatus(runspace, "Watch evaluation canceled. Script remains paused.");
        }
        else if (status is not null && runspace.EditingWatchEntry is null)
        {
            SetWatchStatus(runspace, $"{status}: {request.Expression}");
        }
        return result.WasCanceled;
    }

    private async Task<DebuggerWatchResult?> EvaluateExplicitPausedWatchAsync(RunspaceTabViewModel runspace, WatchContext context,
        string expression, CancellationToken token, QuickWatchViewModel? origin = null)
    {
        if (_isDisposing || !context.IsCurrent(runspace) || !runspace.IsDebuggerStopped || runspace.IsPausedWatchActive ||
            runspace.PendingDebuggerCommand is not null)
        {
            return null;
        }

        runspace.InvalidateDebuggerCommandContext();
        if (!runspace.Session.SupportsPausedWatchInterruption ||
            runspace.CurrentDebuggerStop is not { StopId: > 0, IsAttachedRunspace: false } stop ||
            !stop.CallStack.Any(frame => frame.Index == context.FrameIndex && !frame.IsHostInfrastructure && frame.HasVerifiedLocalScope))
        {
            return await runspace.Session.TryEvaluatePausedWatchAsync(context.StopId, expression, context.FrameIndex,
                DebuggerWatchEvaluationMode.Explicit, token);
        }

        var evaluation = new RunspaceTabViewModel.ActiveWatchEvaluation(context.StopId, origin);
        runspace.PausedWatchEvaluation = evaluation;
        if (origin is null)
        {
            SetWatchStatus(runspace, "Evaluating Watch. Script remains paused.");
        }
        try
        {
            return await runspace.Session.TryEvaluateInterruptibleWatchAsync(context.StopId, expression, context.FrameIndex, evaluation.Id, token);
        }
        finally
        {
            if (ReferenceEquals(runspace.PausedWatchEvaluation, evaluation))
            {
                runspace.PausedWatchEvaluation = null;
            }
        }
    }

    internal Task InterruptPausedWatchAsync() => SelectedRunspace is { PausedWatchEvaluation: { } evaluation } runspace
        ? InterruptPausedWatchAsync(runspace, evaluation) : Task.CompletedTask;

    private async Task InterruptPausedWatchAsync(RunspaceTabViewModel runspace, RunspaceTabViewModel.ActiveWatchEvaluation evaluation)
    {
        if (_isDisposing || !runspace.CanInterruptPausedWatch || !ReferenceEquals(runspace.PausedWatchEvaluation, evaluation))
        {
            return;
        }

        evaluation.InterruptPending = true;
        runspace.NotifyWatchInterruptionChanged();
        if (evaluation.Origin is null)
        {
            SetWatchStatus(runspace, "Requesting Watch cancellation...");
        }
        var accepted = false;
        try
        {
            accepted = await runspace.Session.TryInterruptPausedWatchAsync(evaluation.StopId, evaluation.Id);
        }
        catch (Exception)
        {
            // A completed or disposed debugger is no longer interruptible.
        }
        if (!_isDisposing && ReferenceEquals(runspace.PausedWatchEvaluation, evaluation))
        {
            evaluation.InterruptPending = false;
            evaluation.InterruptAccepted = accepted;
            evaluation.InterruptRejected = !accepted;
            runspace.NotifyWatchInterruptionChanged();
            if (evaluation.Origin is null)
            {
                SetWatchStatus(runspace, accepted ? "Watch cancellation requested. Waiting for Eval to return." :
                    "This part of Watch evaluation cannot be interrupted.");
            }
        }
    }

    private void SetWatchStatus(RunspaceTabViewModel runspace, string status)
    {
        runspace.StatusText = status;
        if (ReferenceEquals(SelectedRunspace, runspace))
        {
            StatusText = status;
        }
    }

    internal bool CancelWatchEdit()
    {
        if (SelectedRunspace is not { EditingWatchEntry: { } entry } runspace)
        {
            return false;
        }

        ClearWatchDraft(runspace);
        SetWatchStatus(runspace, $"Canceled editing watch: {entry.Expression}");
        return true;
    }

    private static void ClearWatchDraft(RunspaceTabViewModel runspace)
    {
        runspace.EditingWatchEntry = null;
        runspace.WatchExpressionInput = string.Empty;
    }
}
