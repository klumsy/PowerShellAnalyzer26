namespace PowerShellAnalyzer.Application.Models;

public sealed record TracepointHit(
    int BreakpointId, int HitCount, string Path, int Line, string Message, IReadOnlyList<TracepointValue> Values)
{
    // Owned captures may include exact step visits for which the engine did not dispatch the action.
    public int? OwnedVisit { get; init; }
}
