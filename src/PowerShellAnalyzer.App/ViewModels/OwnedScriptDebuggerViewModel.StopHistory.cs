namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class OwnedScriptDebuggerViewModel
{
    private readonly DebuggerStopArchive _stopHistory = new();

    public bool CanBrowseStopHistory => !_closing && !_restartPending && !_actionPending && _stopHistory.Count > 0 &&
        PendingHostPrompt is null && (CanResume || _phase == Phase.Finished);
    public bool HasActiveBreakpointHits => CanResume &&
        _stopHistory.Latest is { BreakpointHits.Count: > 0 } latest && latest.StopId == StopId;

    internal IReadOnlyList<DebuggerStopArchive.RecordedStop> CaptureStopHistory() => _stopHistory.Capture();

    private void RecordStop(CapturedStop stop, string reason, DateTimeOffset timestamp) =>
        _stopHistory.Record(stop.Recording, reason, timestamp);

    private void ResetStopHistory() => _stopHistory.Clear();
}
