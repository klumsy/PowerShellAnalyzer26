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
            await LeaveDebuggerStopAsync(runspace, () => runspace.Session.DetachDebuggerAsync(stop)).ConfigureAwait(false);
        }
        catch (InvalidOperationException error)
        {
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (ReferenceEquals(runspace.CurrentDebuggerStop, stop))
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
        InvalidateDebuggerDataTips(runspace);
        runspace.CurrentDebuggerStop = stop;
        runspace.IsApplyingDebuggerStop = true;
        try
        {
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
            var reason = stop.Breakpoints.Count > 0
                ? BreakpointViewModel.DescribeStop(stop.Breakpoints[0]) +
                    (stop.Breakpoints.Count > 1 ? $" (+{stop.Breakpoints.Count - 1} more)" : string.Empty)
                : stop.WasPauseRequested ? "Paused on request" : string.Empty;
            runspace.DebuggerStopReason = stop.IsAttachedRunspace
                ? (reason.Length == 0 ? "Attached runspace" : $"Attached runspace: {reason}")
                : reason;
            runspace.CallStackFrames.Clear();
            foreach (var frame in stop.CallStack)
            {
                var source = frame.Index == stop.ActiveFrameIndex ? stoppedSource : DebuggerSourceLocation.FromFrame(frame);
                runspace.CallStackFrames.Add(new DebuggerCallStackFrameViewModel(frame, source));
            }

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
        if (stop is null || !ReferenceEquals(stop, runspace.CurrentDebuggerStop) || runspace.IsWatchResumePending)
        {
            return;
        }

        if (summary.DebugStopInfo is { } refreshedStop)
        {
            InvalidateDebuggerDataTips(runspace);
            // Console commands refresh scope data, not the stop, selection, or editor location.
            var refreshedFrames = refreshedStop.CallStack.ToDictionary(frame => frame.Index);
            foreach (var frame in runspace.CallStackFrames)
            {
                if (refreshedFrames.TryGetValue(frame.Index, out var refreshedFrame))
                {
                    frame.UpdateScope(refreshedFrame);
                }
            }

            InvalidateWatchContext(runspace);
            PopulateDebuggerLocals(runspace, runspace.SelectedCallStackFrame?.FrameInfo.Locals ?? refreshedStop.Locals);
            _ = RefreshWatchEntriesAsync(runspace, WatchContext.Capture(runspace), DebuggerWatchEvaluationMode.Automatic);
        }

        runspace.StatusText = summary.Errors.Count > 0
            ? $"Debugger command failed: {commandText}"
            : $"Debugger command completed: {commandText}";
        if (ReferenceEquals(SelectedRunspace, runspace))
        {
            StatusText = runspace.StatusText;
        }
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
        InvalidateDebuggerDataTips(runspace);
        if (runspace.CurrentDebuggerStop is not null)
        {
            InvalidateInspectorSnapshot(runspace);
        }
        runspace.CurrentDebuggerStop = null;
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
        DebuggerSourceLocation source, long revision)
    {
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
            if (revision != _debuggerSourceRevision || !ReferenceEquals(SelectedRunspace, runspace) ||
                !ReferenceEquals(runspace.CurrentDebuggerStop, stop) || runspace.IsWatchResumePending)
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
                    return;
                }

                document = CreateDocumentTab(Path.GetFileName(source.FilePath), text, source.FilePath);
                Documents.Add(document);
            }

            ApplyReveal(document);
        });

        void ApplyReveal(DocumentTabViewModel document)
        {
            frame?.SetSourceAvailable(true);
            SelectedDocument = document;
            if (!SameDebuggerBuffer(stop, source, document, frame?.FrameInfo))
            {
                return;
            }
            var previousOffset = document.CaretOffset;
            MoveCaretToLine(document, source.Line, source.Column);
            if (document.CaretOffset == previousOffset)
            {
                document.RevealDebuggerCaret();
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
