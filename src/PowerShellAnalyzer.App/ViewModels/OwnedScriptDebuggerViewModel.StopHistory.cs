namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class OwnedScriptDebuggerViewModel
{
    private readonly DebuggerStopArchive _stopHistory = new();

    public bool CanBrowseStopHistory => !_closing && !_restartPending && !_actionPending && _stopHistory.Count > 0 &&
        PendingHostPrompt is null && (CanResume || _phase == Phase.Finished);
    public bool HasActiveBreakpointHits => CanResume && StopId is { } id && _stopHistory.LatestHasBreakpointHits(_launchGeneration, id);

    internal IReadOnlyList<DebuggerStopArchive.RecordedStop> CaptureStopHistory() => _stopHistory.Capture();

    internal DebuggerStopArchive.RecordedStop? CaptureCurrentDebuggerSnapshot() =>
        !_closing && !_restartPending && !_actionPending && _phase == Phase.Paused && StopId is { } stopId
            ? _stopHistory.CaptureLatest(_launchGeneration, stopId) : null;

    private void RecordStop(CapturedStop stop, string reason, DateTimeOffset timestamp, long generation) =>
        _stopHistory.Record(stop.Recording, reason, timestamp, generation);

    private void ResetStopHistory() => _stopHistory.Clear();
}
