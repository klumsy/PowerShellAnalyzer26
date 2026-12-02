namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class RunspaceTabViewModel
{
    private readonly DebuggerStopArchive _debuggerStopArchive = new();
    private long _debuggerStopDeliveryId;

    public bool HasDebuggerStopHistory => _debuggerStopArchive.Count > 0;
    public bool CanBrowseDebuggerStopHistory => HasDebuggerStopHistory && !IsRetired && !IsDebuggerRunning && !HasPendingHostPrompt;
    public bool HasActiveBreakpointHits => CurrentDebuggerStop is { StopId: > 0 } stop &&
        _debuggerStopArchive.Latest is { BreakpointHits.Count: > 0 } latest && latest.StopId == stop.StopId;

    internal IReadOnlyList<DebuggerStopArchive.RecordedStop> CaptureDebuggerStopHistory() => _debuggerStopArchive.Capture();

    internal void RecordDebuggerStop(long deliveryId, DebuggerStopArchive.StopCapture stop, DateTimeOffset timestamp)
    {
        if (stop.StopId <= 0) return;
        if (_debuggerStopDeliveryId != deliveryId)
        {
            _debuggerStopDeliveryId = deliveryId;
            _debuggerStopArchive.Clear();
        }

        var reason = string.IsNullOrWhiteSpace(DebuggerStopReason) ? "Debugger stop" : DebuggerStopReason;
        if (_debuggerStopArchive.Record(stop, reason, timestamp))
        {
            OnPropertyChanged(nameof(HasDebuggerStopHistory));
            OnPropertyChanged(nameof(CanBrowseDebuggerStopHistory));
            OnPropertyChanged(nameof(HasActiveBreakpointHits));
        }
    }
}
