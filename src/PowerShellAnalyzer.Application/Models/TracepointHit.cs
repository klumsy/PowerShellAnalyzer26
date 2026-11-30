namespace PowerShellAnalyzer.Application.Models;

public sealed record TracepointHit(
    int BreakpointId, int HitCount, string Path, int Line, string Message, IReadOnlyList<TracepointValue> Values);
