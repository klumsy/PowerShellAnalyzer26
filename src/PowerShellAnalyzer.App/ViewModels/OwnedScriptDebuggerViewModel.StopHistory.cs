namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class OwnedScriptDebuggerViewModel
{
    private readonly DebuggerStopArchive _stopHistory = new();

    public bool CanBrowseStopHistory => !_closing && !_restartPending && !_actionPending && _stopHistory.Count > 0 &&
        PendingHostPrompt is null && (CanResume || _phase == Phase.Finished);

    internal IReadOnlyList<DebuggerStopArchive.RecordedStop> CaptureStopHistory() => _stopHistory.Capture();

    private void RecordStop(CapturedStop stop, string reason, DateTimeOffset timestamp)
    {
        var active = stop.Frames.FirstOrDefault(static frame => frame.IsActive);
        var locals = active is { HasVerifiedLocalScope: true } ? stop.Locals : [];
        _stopHistory.Record(stop.StopId, stop.Location, reason, active?.FunctionName, timestamp, active?.Excerpt,
            locals.Select(static local => new DebuggerStopArchive.RecordedLocal(local.Name, local.Type, local.Value,
                local.ChangeBadge, local.PreviousValue) { HasComparableValue = local.HasComparableCapture }),
            locals.Count, active is { HasVerifiedLocalScope: true });
    }

    private void ResetStopHistory() => _stopHistory.Clear();
}
