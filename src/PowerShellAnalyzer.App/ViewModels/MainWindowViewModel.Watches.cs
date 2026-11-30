using Avalonia.Threading;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    private readonly record struct WatchContext(
        long Version, DebuggerWatchEvaluationSource Source, int FrameIndex, string FrameDisplay)
    {
        public static WatchContext Capture(RunspaceTabViewModel runspace) => runspace.IsDebuggerStopped
            ? new(runspace.WatchContextVersion, DebuggerWatchEvaluationSource.DebuggerFrame,
                GetSelectedDebuggerFrameIndex(runspace), runspace.SelectedCallStackFrame?.Summary ?? "Frame 0")
            : new(runspace.WatchContextVersion, DebuggerWatchEvaluationSource.LiveRunspace, -1, "Live runspace");

        public bool IsCurrent(RunspaceTabViewModel runspace) =>
            Version == runspace.WatchContextVersion && !runspace.IsWatchResumePending;
    }

    private readonly record struct WatchRequest(DebuggerWatchEntryViewModel Entry, string Expression, long Version)
    {
        public static WatchRequest Claim(DebuggerWatchEntryViewModel entry) =>
            new(entry, entry.Expression, ++entry.WatchRequestVersion);

        public bool IsCurrent(RunspaceTabViewModel runspace) =>
            Version == Entry.WatchRequestVersion && runspace.WatchEntries.Contains(Entry);
    }

    private static void InvalidateWatchContext(RunspaceTabViewModel runspace)
    {
        runspace.WatchContextVersion++;
        foreach (var entry in runspace.WatchEntries)
        {
            if (entry.EvaluationState == DebuggerWatchEvaluationState.Evaluating)
            {
                SetDeferredWatchValue(runspace, entry);
            }
        }
    }

    private void ApplyWatchDebuggerStop(RunspaceTabViewModel runspace, DebugStopInfo stopInfo)
    {
        runspace.IsApplyingWatchStop = true;
        try
        {
            runspace.IsWatchResumePending = false;
            if (runspace.IsDebuggerStopped)
            {
                InvalidateWatchContext(runspace);
            }

            runspace.StoppedScriptPath = stopInfo.ScriptPath;
            runspace.IsDebuggerStopped = true;
            SetWatchEntriesEvaluable(runspace, canEvaluate: true);
            RefreshBreakpointDisplay(runspace);
            ApplyDebugStopInfo(runspace, stopInfo);
        }
        finally
        {
            runspace.IsApplyingWatchStop = false;
        }

        _ = RefreshWatchEntriesAsync(runspace, WatchContext.Capture(runspace));
    }

    private void OnWatchFrameChanged(RunspaceTabViewModel runspace)
    {
        if (runspace.IsDebuggerStopped && !runspace.IsApplyingWatchStop && !runspace.IsWatchResumePending)
        {
            InvalidateWatchContext(runspace);
            _ = RefreshSelectedDebuggerFrameAsync(runspace);
        }
    }

    private static async Task LeaveWatchDebuggerStopAsync(RunspaceTabViewModel runspace, Func<Task> resume)
    {
        // The session can still return a queued reply before its Resumed event reaches the UI.
        var version = await Dispatcher.UIThread.InvokeAsync<long?>(() =>
        {
            if (!runspace.IsDebuggerStopped || runspace.IsWatchResumePending)
            {
                return null;
            }

            runspace.IsWatchResumePending = true;
            InvalidateWatchContext(runspace);
            return runspace.WatchContextVersion;
        });

        try
        {
            await resume().ConfigureAwait(false);
        }
        catch
        {
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (runspace.WatchContextVersion == version)
                {
                    runspace.IsWatchResumePending = false;
                }
            });
            throw;
        }
    }

    private Task EvaluateWatchExpressionAsync() =>
        Dispatcher.UIThread.InvokeAsync(() => EvaluateWatchInputAsync(evaluateLive: false));

    private Task EvaluateWatchExpressionNowAsync() =>
        Dispatcher.UIThread.InvokeAsync(() => EvaluateWatchInputAsync(evaluateLive: true));

    private Task EvaluateWatchInputAsync(bool evaluateLive)
    {
        var runspace = SelectedRunspace;
        if (runspace is null || runspace.IsWatchResumePending || (evaluateLive && runspace.IsDebuggerStopped))
        {
            return Task.CompletedTask;
        }

        var expression = !string.IsNullOrWhiteSpace(runspace.WatchExpressionInput)
            ? runspace.WatchExpressionInput.Trim()
            : evaluateLive ? runspace.SelectedWatchEntry?.Expression : null;
        if (string.IsNullOrWhiteSpace(expression))
        {
            return Task.CompletedTask;
        }

        var entry = ResolveWatchEntryForInput(runspace, expression);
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

        runspace.EditingWatchEntry = null;
        SyncPinnedWatchEntries(runspace);
        var status = runspace.IsDebuggerStopped ? "Watch evaluated in frame" : "Watch evaluated in runspace";
        return EvaluateWatchRequestAsync(runspace, context, WatchRequest.Claim(entry), status);
    }

    private Task RefreshWatchEntryAsync(DebuggerWatchEntryViewModel? entry) =>
        Dispatcher.UIThread.InvokeAsync(() =>
        {
            var runspace = SelectedRunspace;
            if (runspace is null || entry is null || runspace.IsWatchResumePending || !runspace.WatchEntries.Contains(entry))
            {
                return Task.CompletedTask;
            }

            var status = runspace.IsDebuggerStopped ? "Watch refreshed in frame" : "Watch evaluated in runspace";
            return EvaluateWatchRequestAsync(runspace, WatchContext.Capture(runspace), WatchRequest.Claim(entry), status);
        });

    private Task RefreshSelectedDebuggerFrameAsync() =>
        Dispatcher.UIThread.InvokeAsync(() => SelectedRunspace is { } runspace
            ? RefreshSelectedDebuggerFrameAsync(runspace)
            : Task.CompletedTask);

    private Task RefreshSelectedDebuggerFrameAsync(RunspaceTabViewModel runspace)
    {
        if (!runspace.IsDebuggerStopped || runspace.IsWatchResumePending)
        {
            return Task.CompletedTask;
        }

        var context = WatchContext.Capture(runspace);
        PopulateDebuggerLocals(runspace, runspace.SelectedCallStackFrame?.FrameInfo.Locals ?? []);
        return RefreshWatchEntriesAsync(runspace, context);
    }

    private async Task RefreshWatchEntriesAsync(RunspaceTabViewModel runspace, WatchContext context)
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

            await EvaluateWatchRequestAsync(runspace, context, request);
        }
    }

    private async Task EvaluateWatchRequestAsync(
        RunspaceTabViewModel runspace, WatchContext context, WatchRequest request, string? status = null)
    {
        // Request identity, collection membership, and result application stay on the UI thread.
        if (!context.IsCurrent(runspace) || !request.IsCurrent(runspace))
        {
            return;
        }

        ApplyWatchEvaluationState(runspace, request.Entry, context);
        if (runspace.EditingWatchEntry is null)
        {
            runspace.SelectedWatchEntry = request.Entry;
        }

        var inDebugger = context.Source == DebuggerWatchEvaluationSource.DebuggerFrame;
        ExecutionSummary summary;
        try
        {
            summary = inDebugger
                ? await runspace.Session.ExecuteDebuggerCommandAsync(BuildWatchCommand(request.Expression), context.FrameIndex)
                : await runspace.Session.ExecuteWatchExpressionAsync(request.Expression);
        }
        catch (InvalidOperationException exception) when (inDebugger)
        {
            // A resumed session can reject a queued command before the UI processes the event.
            summary = new ExecutionSummary(request.Expression, WasStopped: false, [], [exception.Message]);
        }

        if (!context.IsCurrent(runspace) || !request.IsCurrent(runspace))
        {
            return;
        }

        ApplyWatchResult(runspace, request.Entry, summary, context);
        if (status is not null && runspace.EditingWatchEntry is null)
        {
            SetWatchStatus(runspace, $"{status}: {request.Expression}");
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
}
