using Avalonia.Threading;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    private long _debuggerSourceRevision;
    private DocumentTabViewModel? _executionMarkerDocument;

    internal event EventHandler? DebuggerDataTipsInvalidated;

    private bool CanPauseDebugger() => SelectedRunspace is { IsDebuggerRunning: true, IsDebuggerPausePending: false };

    private async Task PauseDebuggerAsync()
    {
        if (!CanPauseDebugger() || SelectedRunspace is not { } runspace)
        {
            return;
        }

        runspace.IsDebuggerPausePending = true;
        StatusText = runspace.StatusText = "Pause requested. Waiting for a PowerShell statement.";
        if (!await runspace.Session.RequestDebuggerPauseAsync() && runspace.IsDebuggerPausePending)
        {
            runspace.IsDebuggerPausePending = false;
            runspace.StatusText = "The debugger could not pause this execution.";
            if (ReferenceEquals(SelectedRunspace, runspace))
            {
                StatusText = runspace.StatusText;
            }
        }
    }

    private bool CanDetachDebugger() => SelectedRunspace is
        { IsDebuggerStopped: true, IsWatchResumePending: false, CurrentDebuggerStop.IsAttachedRunspace: true };

    private async Task DetachDebuggerAsync()
    {
        if (!CanDetachDebugger() || SelectedRunspace is not { CurrentDebuggerStop: { } stop } runspace)
        {
            return;
        }

        try
        {
            await LeaveWatchDebuggerStopAsync(runspace, () => runspace.Session.TryDetachDebuggerAsync(stop), stop).ConfigureAwait(false);
        }
        catch (InvalidOperationException error)
        {
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (MatchesDebuggerStop(runspace.CurrentDebuggerStop, stop))
                {
                    runspace.StatusText = error.Message;
                    if (ReferenceEquals(SelectedRunspace, runspace))
                    {
                        StatusText = error.Message;
                    }
                }
            });
        }
    }

    private static bool MatchesDebuggerStop(DebugStopInfo? current, DebugStopInfo expected) =>
        expected.StopId != 0 ? current?.StopId == expected.StopId : ReferenceEquals(current, expected);

    private bool CanShowNextStatement() => SelectedRunspace is { } runspace &&
        GetVerifiedPausedStatement(runspace) is not null;

    internal static bool CanRevealDebuggerSessionStop(RunspaceTabViewModel runspace) =>
        GetVerifiedPausedStatement(runspace) is not null;

    private Task ShowNextStatementAsync()
    {
        if (SelectedRunspace is not { } runspace || GetVerifiedPausedStatement(runspace) is not { } statement)
        {
            return Task.CompletedTask;
        }

        // Do not select a stack frame: that intentionally refreshes its watches.
        return RevealDebuggerSourceAsync(runspace, statement.Stop, frame: null, statement.Location,
            ++_debuggerSourceRevision, statement.SourceText);
    }

    private static (DebugStopInfo Stop, DebuggerSourceLocation Location, string SourceText)? GetVerifiedPausedStatement(
        RunspaceTabViewModel runspace)
    {
        if (runspace is not { IsDebuggerStopped: true, IsWatchResumePending: false, PendingDebuggerCommand: null,
                CurrentDebuggerStop: { StopId: > 0, Column: > 0, IsAttachedRunspace: false } stop } ||
            DebuggerSourceLocation.FromStop(stop) is not { } location)
        {
            return null;
        }

        var activeFrame = stop.CallStack.FirstOrDefault(frame => frame.Index == stop.ActiveFrameIndex);
        return activeFrame is { IsHostInfrastructure: false, DataTips.SourceText: { Length: > 0 } text } &&
            activeFrame.Line == location.Line && PathsEqual(activeFrame.ScriptPath, location.FilePath)
            ? (stop, location, text) : null;
    }

    private bool CanRunToCursor() => SelectedDocument is { } document && (SelectedRunspace switch
    {
        { IsBusy: false, IsDebuggerStopped: false, IsStartingProfile: false } => true,
        { IsDebuggerStopped: true, IsWatchResumePending: false, IsPausedWatchActive: false, PendingDebuggerCommand: null,
            CurrentDebuggerStop: { StopId: > 0, IsAttachedRunspace: false } stop } =>
            GetRunToCursorSourcePath(stop, document) is not null,
        _ => false
    });

    private static string? GetRunToCursorSourcePath(DebugStopInfo stop, DocumentTabViewModel document) =>
        IsBreakpointForDocument(document, stop.ScriptPath) ? stop.ScriptPath :
            stop.CallStack.FirstOrDefault(frame => !frame.IsHostInfrastructure && frame.DataTips?.SourceText is { Length: > 0 } &&
                Path.IsPathFullyQualified(frame.ScriptPath) && IsBreakpointForDocument(document, frame.ScriptPath))?.ScriptPath;

    private async Task RunToCursorAsync()
    {
        if (!CanRunToCursor() || SelectedRunspace is not { } runspace || SelectedDocument is not { } document)
        {
            return;
        }

        if (!runspace.IsDebuggerStopped)
        {
            await LaunchDebugDocumentAsync(stepAtEntry: false, new(document.CaretLine, document.CaretColumn)).ConfigureAwait(false);
            return;
        }

        if (runspace.CurrentDebuggerStop is not { } stop || GetRunToCursorSourcePath(stop, document) is not { } path)
        {
            return;
        }

        var request = new RunToCursorRequest(stop.StopId, path, document.Text, document.CaretLine, document.CaretColumn);
        var result = RunToCursorResult.StopChanged;
        await LeaveWatchDebuggerStopAsync(runspace, async () =>
        {
            result = await runspace.Session.RunToCursorAsync(request).ConfigureAwait(false);
            return result == RunToCursorResult.Started;
        }, stop).ConfigureAwait(false);

        var message = result switch
        {
            RunToCursorResult.SourceChanged => "Run to Cursor needs the original running source. Restore that text or restart debugging.",
            RunToCursorResult.NotExecutable => "Run to Cursor needs another executable statement in the running script.",
            RunToCursorResult.BreakpointUnavailable => "PowerShell could not bind a temporary breakpoint at the cursor.",
            _ => null
        };
        if (message is not null)
        {
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (MatchesDebuggerStop(runspace.CurrentDebuggerStop, stop))
                {
                    runspace.StatusText = message;
                    if (ReferenceEquals(SelectedRunspace, runspace))
                    {
                        StatusText = message;
                    }
                }
            });
        }
    }

    internal DebugDataTipSnapshot? GetDebuggerDataTips(DocumentTabViewModel document)
    {
        if (ReferenceEquals(SelectedDocument, document) &&
            SelectedRunspace is { IsDebuggerStopped: true, CurrentDebuggerStop: not null, IsWatchResumePending: false,
                IsApplyingDebuggerStop: false, SelectedCallStackFrame.FrameInfo: { DataTips: { } snapshot } frame } &&
            IsBreakpointForDocument(document, frame.ScriptPath) &&
            string.Equals(document.Text, snapshot.SourceText, StringComparison.Ordinal))
        {
            return snapshot;
        }

        return null;
    }

    private void InvalidateDebuggerDataTips(RunspaceTabViewModel runspace)
    {
        if (ReferenceEquals(SelectedRunspace, runspace))
        {
            DebuggerDataTipsInvalidated?.Invoke(this, EventArgs.Empty);
        }
    }

    private void ApplyDebuggerStop(RunspaceTabViewModel runspace, DebugStopInfo stop)
    {
        runspace.IsApplyingDebuggerStop = true;
        try
        {
            InvalidateDebuggerDataTips(runspace);
            runspace.CurrentDebuggerStop = stop;
            runspace.IsWatchResumePending = false;
            if (runspace.IsDebuggerStopped)
            {
                InvalidateWatchContext(runspace);
            }

            runspace.IsDebuggerStopped = true;
            runspace.IsDebuggerPausePending = false;
            RetireDebuggerInspectorTargets(runspace);
            SetWatchEntriesEvaluable(runspace, canEvaluate: true);
            RefreshBreakpointDisplay(runspace);

            var stoppedSource = DebuggerSourceLocation.FromStop(stop);
            runspace.DebugLocation = stoppedSource is { } location ? $"Paused at {location.DisplayText}" : "Paused: source unavailable";
            var reason = stop.WasRunToCursor ? "Run to cursor" : stop.Breakpoints.Count > 0
                ? BreakpointViewModel.DescribeStop(stop.Breakpoints[0]) +
                    (stop.Breakpoints.Count > 1 ? $" (+{stop.Breakpoints.Count - 1} more)" : string.Empty)
                : stop.WasPauseRequested ? "Paused on request" : string.Empty;
            runspace.DebuggerStopReason = stop.AttachedProcessId is { } pid
                ? (reason.Length == 0 ? $"Attached to process {pid}" : $"Process {pid}: {reason}")
                : stop.IsAttachedRunspace
                ? (reason.Length == 0 ? "Attached runspace" : $"Attached runspace: {reason}")
                : reason;
            runspace.SetCallStackFrames(stop.CallStack.Select(frame => new DebuggerCallStackFrameViewModel(frame,
                frame.Index == stop.ActiveFrameIndex ? stoppedSource : DebuggerSourceLocation.FromFrame(frame))).ToArray());

            runspace.SelectedCallStackFrame = runspace.CallStackFrames.FirstOrDefault(frame => frame.Index == stop.ActiveFrameIndex)
                ?? runspace.CallStackFrames.FirstOrDefault();
            PopulateDebuggerLocals(runspace, runspace.SelectedCallStackFrame?.FrameInfo.Locals ?? stop.Locals);
            runspace.DetailsText = string.IsNullOrWhiteSpace(stop.InvocationName) || stop.InvocationName is "." or "&"
                ? runspace.DebugLocation
                : $"{runspace.DebugLocation} via {stop.InvocationName}.";
            runspace.StatusText = runspace.DetailsText;
        }
        finally
        {
            runspace.IsApplyingDebuggerStop = false;
        }

        InvalidateDebuggerDataTips(runspace);

        if (ReferenceEquals(SelectedRunspace, runspace))
        {
            RefreshDebuggerExecutionMarker();
            QueueDebuggerSourceReveal(runspace, frame: null);
        }

        _ = RefreshWatchEntriesAsync(runspace, WatchContext.Capture(runspace), DebuggerWatchEvaluationMode.Automatic);
    }

    private void ApplyDebuggerExecutionSummary(
        RunspaceTabViewModel runspace, DebugStopInfo? stop, ExecutionSummary summary, string commandText)
    {
        if (stop is null || !MatchesDebuggerStop(runspace.CurrentDebuggerStop, stop) || runspace.IsWatchResumePending)
        {
            return;
        }

        if (summary.DebugStopInfo is { } refreshedStop)
        {
            RefreshDebuggerScopes(runspace, refreshedStop);
        }

        runspace.StatusText = summary.WasStopped
            ? "Debug Console evaluation canceled. Script remains paused."
            : summary.Errors.Count > 0
            ? $"Debugger command failed: {commandText}"
            : $"Debugger command completed: {commandText}";
        if (ReferenceEquals(SelectedRunspace, runspace))
        {
            StatusText = runspace.StatusText;
        }
    }

    private bool CanStopOrCancelDebuggerCommand() =>
        SelectedRunspace is { IsPausedWatchActive: false } runspace &&
        (runspace.PendingDebuggerCommand is null ||
            runspace.PendingDebuggerCommand is { CanInterrupt: true, InterruptRequested: false } pending &&
            runspace.PendingHostPrompt is null && runspace.CurrentDebuggerStop?.StopId == pending.StopId);

    private async Task CancelDebuggerConsoleCommandAsync(RunspaceTabViewModel runspace,
        RunspaceTabViewModel.PendingDebuggerConsoleCommand pending)
    {
        if (!CanStopOrCancelDebuggerCommand() || !ReferenceEquals(runspace.PendingDebuggerCommand, pending))
        {
            return;
        }

        pending.InterruptRequested = true;
        StopCommand.NotifyCanExecuteChanged();
        SetWatchStatus(runspace, "Requesting Debug Console cancellation...");
        bool accepted;
        try
        {
            accepted = await runspace.Session.TryInterruptDebuggerConsoleCommandAsync(pending.StopId, pending.SubmissionId);
        }
        catch (InvalidOperationException)
        {
            accepted = false;
        }
        if (ReferenceEquals(runspace.PendingDebuggerCommand, pending))
        {
            pending.InterruptRequested = accepted;
            StopCommand.NotifyCanExecuteChanged();
            SetWatchStatus(runspace, accepted ? "Cancellation requested. Script remains paused until evaluation returns." :
                "Could not interrupt this part of the Debug Console evaluation.");
        }
    }

    private void RefreshDebuggerScopes(RunspaceTabViewModel runspace, DebugStopInfo refreshedStop)
    {
        // A scope update is not a stop, frame selection, or editor navigation.
        var selectedLocal = runspace.SelectedDebuggerLocal?.Name;
        var refreshedFrames = refreshedStop.CallStack.ToDictionary(frame => frame.Index);
        foreach (var frame in runspace.CallStackFrames)
        {
            if (refreshedFrames.TryGetValue(frame.Index, out var refreshedFrame))
            {
                frame.UpdateScope(refreshedFrame);
            }
        }

        InvalidateWatchContext(runspace);
        PopulateDebuggerLocals(runspace, runspace.SelectedCallStackFrame?.FrameInfo.Locals ?? refreshedStop.Locals, selectedLocal);
        InvalidateDebuggerDataTips(runspace);
        _ = RefreshWatchEntriesAsync(runspace, WatchContext.Capture(runspace), DebuggerWatchEvaluationMode.Automatic);
    }

    internal async Task<string?> SetDebuggerLocalValueAsync(RunspaceTabViewModel runspace, DebugStopInfo stop,
        DebuggerCallStackFrameViewModel frame, DebuggerVariableViewModel local, string text, CancellationToken cancellationToken)
    {
        if (!IsCurrentCapture() || !ReferenceEquals(SelectedRunspace, runspace) ||
            !ReferenceEquals(runspace.SelectedCallStackFrame, frame) || !ReferenceEquals(runspace.SelectedDebuggerLocal, local) ||
            !runspace.DebuggerLocalRows.Contains(local))
        {
            return "The paused value is no longer current. Reopen it from Locals.";
        }

        var result = await runspace.Session.SetDebuggerLocalValueAsync(stop, frame.Index, local.VariableInfo, text, cancellationToken);
        if (result is { WasApplied: true, RefreshedStop: { } refreshed } && IsCurrentCapture())
        {
            RefreshDebuggerScopes(runspace, refreshed);
        }
        return result.Error;

        bool IsCurrentCapture() => runspace is { IsDebuggerStopped: true, IsWatchResumePending: false } &&
            ReferenceEquals(runspace.CurrentDebuggerStop, stop) && runspace.CallStackFrames.Contains(frame) &&
            frame.FrameInfo.Locals.Any(variable => ReferenceEquals(variable, local.VariableInfo));
    }

    private void OnDebuggerSourceFrameChanged(RunspaceTabViewModel runspace)
    {
        InvalidateDebuggerDataTips(runspace);
        if (ReferenceEquals(SelectedRunspace, runspace) && !runspace.IsApplyingDebuggerStop &&
            runspace.CurrentDebuggerStop is not null)
        {
            if (runspace.SelectedCallStackFrame is { } frame)
            {
                QueueDebuggerSourceReveal(runspace, frame);
            }
            else
            {
                _debuggerSourceRevision++;
            }
        }
    }

    private void OnDebuggerRunspaceChanged()
    {
        DebuggerDataTipsInvalidated?.Invoke(this, EventArgs.Empty);
        _debuggerSourceRevision++;
        RefreshDebuggerExecutionMarker();
        if (SelectedRunspace is { CurrentDebuggerStop: not null } runspace)
        {
            QueueDebuggerSourceReveal(runspace, runspace.SelectedCallStackFrame);
        }
    }

    private void OnDebuggerDocumentChanged()
    {
        DebuggerDataTipsInvalidated?.Invoke(this, EventArgs.Empty);
        _debuggerSourceRevision++;
        RefreshDebuggerExecutionMarker();
    }

    private void ClearDebuggerSourceStop(RunspaceTabViewModel runspace)
    {
        if (runspace.CurrentDebuggerStop is not null)
        {
            InvalidateInspectorSnapshot(runspace);
        }
        runspace.CurrentDebuggerStop = null;
        InvalidateDebuggerDataTips(runspace);
        RetireDebuggerInspectorTargets(runspace);
        runspace.DebuggerStopReason = string.Empty;
        if (ReferenceEquals(SelectedRunspace, runspace))
        {
            _debuggerSourceRevision++;
            RefreshDebuggerExecutionMarker();
        }
    }

    private void RefreshDebuggerExecutionMarker()
    {
        var stop = SelectedRunspace?.CurrentDebuggerStop;
        var location = stop is not null ? DebuggerSourceLocation.FromStop(stop) : null;
        var document = location is { } source ? FindDocumentForPath(source.FilePath) : null;
        if (!ReferenceEquals(_executionMarkerDocument, document))
        {
            if (_executionMarkerDocument is { } oldDocument)
            {
                oldDocument.CurrentExecutionLine = null;
                oldDocument.ExecutionSourceMismatch = false;
            }
            _executionMarkerDocument = document;
        }

        if (document is not null && stop is not null && location is { } activeLocation)
        {
            var matchingSource = SameDebuggerBuffer(stop, activeLocation, document);
            document.CurrentExecutionLine = matchingSource ? activeLocation.Line : null;
            document.ExecutionSourceMismatch = !matchingSource;
        }
    }

    private static bool SameDebuggerBuffer(DebugStopInfo stop, DebuggerSourceLocation source,
        DocumentTabViewModel document, DebugCallStackFrameInfo? selectedFrame = null)
    {
        var frame = selectedFrame ?? stop.CallStack.FirstOrDefault(item =>
            item.Index == stop.ActiveFrameIndex && PathsEqual(item.ScriptPath, source.FilePath));
        if (frame?.DataTips?.SourceText is not { } runningText || runningText == document.Text)
        {
            return true;
        }

        // A change below the invoked statement doesn't invalidate its coordinates.
        return ThroughLine(runningText, source.Line).SequenceEqual(ThroughLine(document.Text, source.Line));

        static ReadOnlySpan<char> ThroughLine(string text, int line)
        {
            var currentLine = 1;
            for (var i = 0; i < text.Length; i++)
            {
                if (text[i] is not ('\r' or '\n'))
                {
                    continue;
                }
                if (currentLine == line)
                {
                    return text.AsSpan(0, i);
                }
                if (text[i] == '\r' && i + 1 < text.Length && text[i + 1] == '\n')
                {
                    i++;
                }
                currentLine++;
            }
            return text.AsSpan();
        }
    }

    private void QueueDebuggerSourceReveal(RunspaceTabViewModel runspace, DebuggerCallStackFrameViewModel? frame)
    {
        // Even a frame with no source supersedes a previous in-flight reveal.
        var revision = ++_debuggerSourceRevision;
        if (runspace.CurrentDebuggerStop is not { } stop || runspace.IsWatchResumePending)
        {
            return;
        }

        var source = frame is null ? DebuggerSourceLocation.FromStop(stop) : frame.Source;
        if (source is { } location)
        {
            frame ??= runspace.CallStackFrames.FirstOrDefault(item => item.Index == stop.ActiveFrameIndex);
            _ = RevealDebuggerSourceAsync(runspace, stop, frame, location, revision);
        }
    }

    private async Task RevealDebuggerSourceAsync(
        RunspaceTabViewModel runspace, DebugStopInfo stop, DebuggerCallStackFrameViewModel? frame,
        DebuggerSourceLocation source, long revision, string? expectedSource = null)
    {
        bool IsCurrent() => revision == _debuggerSourceRevision && ReferenceEquals(SelectedRunspace, runspace) &&
            MatchesDebuggerStop(runspace.CurrentDebuggerStop, stop) && !runspace.IsWatchResumePending &&
            (expectedSource is null || (runspace.IsDebuggerStopped && runspace.PendingDebuggerCommand is null));

        if (!IsCurrent())
        {
            return;
        }

        if (FindDocumentForPath(source.FilePath) is { } existing)
        {
            ApplyReveal(existing);
            return;
        }

        string? text;
        try
        {
            text = await Task.Run(() => _workspaceFileService.ReadAllTextAsync(source.FilePath)).ConfigureAwait(false);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            text = null;
        }

        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            if (!IsCurrent())
            {
                return;
            }

            // A file may have been opened (and edited) independently while the read was running.
            var document = FindDocumentForPath(source.FilePath);
            if (document is null)
            {
                if (text is null)
                {
                    frame?.SetSourceAvailable(false);
                    ReportExplicitReveal("Show Next Statement: the paused source is unavailable.");
                    return;
                }

                if (!MatchesExpectedSource(text))
                {
                    return;
                }

                document = CreateDocumentTab(Path.GetFileName(source.FilePath), text, source.FilePath);
                Documents.Add(document);
            }

            ApplyReveal(document);
        });

        void ApplyReveal(DocumentTabViewModel document)
        {
            if (!MatchesExpectedSource(document.Text))
            {
                return;
            }

            frame?.SetSourceAvailable(true);
            var origin = expectedSource is null ? null : CaptureSourceNavigationPoint();
            SelectedDocument = document;
            if (!SameDebuggerBuffer(stop, source, document, frame?.FrameInfo))
            {
                return;
            }
            MoveCaretToLine(document, source.Line, source.Column);
            RecordSourceJump(origin, document, document.CaretOffset);
            document.RevealDebuggerCaret();
            ReportExplicitReveal($"Showing paused statement at {source.DisplayText}.");
        }

        bool MatchesExpectedSource(string text)
        {
            if (expectedSource is null || string.Equals(expectedSource, text, StringComparison.Ordinal))
            {
                return true;
            }

            ReportExplicitReveal("Show Next Statement: the editor or file no longer matches the paused source.");
            return false;
        }

        void ReportExplicitReveal(string message)
        {
            if (expectedSource is not null)
            {
                StatusText = runspace.StatusText = message;
            }
        }
    }
}

internal readonly record struct DebuggerSourceLocation(string FilePath, int Line, int Column)
{
    public string DisplayText => $"{Path.GetFileName(FilePath)}:{Line}:{Column}";

    public static DebuggerSourceLocation? FromStop(DebugStopInfo stop) => Create(stop.ScriptPath, stop.Line, stop.Column);

    public static DebuggerSourceLocation? FromFrame(DebugCallStackFrameInfo frame) => Create(frame.ScriptPath, frame.Line, frame.Column);

    private static DebuggerSourceLocation? Create(string? path, int line, int column) =>
        !string.IsNullOrEmpty(path) && line > 0 && Path.IsPathFullyQualified(path)
            ? new(path, line, Math.Max(1, column))
            : null;
}
