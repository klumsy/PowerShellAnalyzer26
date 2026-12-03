namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class RunspaceTabViewModel
{
    private readonly DebuggerStopArchive _debuggerStopArchive = new();

    public bool HasDebuggerStopHistory => _debuggerStopArchive.Count > 0;
    public bool CanBrowseDebuggerStopHistory => HasDebuggerStopHistory && !IsRetired && !IsDebuggerRunning && !HasPendingHostPrompt;
    public bool HasActiveBreakpointHits => CurrentDebuggerStop is { StopId: > 0 } stop &&
        _debuggerStopArchive.LatestHasBreakpointHits(ExecutionDeliveryId, stop.StopId);

    internal IReadOnlyList<DebuggerStopArchive.RecordedStop> CaptureDebuggerStopHistory() => _debuggerStopArchive.Capture();

    internal DebuggerStopArchive.RecordedStop? CaptureCurrentDebuggerSnapshot() =>
        !IsRetired && IsDebuggerStopped && !IsWatchResumePending && !IsApplyingDebuggerStop && CurrentDebuggerStop is { StopId: > 0 } stop
            ? _debuggerStopArchive.CaptureLatest(ExecutionDeliveryId, stop.StopId) : null;

    internal void RecordDebuggerStop(long deliveryId, DebuggerStopArchive.StopCapture stop, DateTimeOffset timestamp)
    {
        var reason = string.IsNullOrWhiteSpace(DebuggerStopReason) ? "Debugger stop" : DebuggerStopReason;
        if (_debuggerStopArchive.Record(stop, reason, timestamp, deliveryId))
        {
            OnPropertyChanged(nameof(HasDebuggerStopHistory));
            OnPropertyChanged(nameof(CanBrowseDebuggerStopHistory));
            OnPropertyChanged(nameof(HasActiveBreakpointHits));
        }
    }
}
