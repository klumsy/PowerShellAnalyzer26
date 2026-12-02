namespace PowerShellAnalyzer.Application.Models;

public sealed record EditorLineBreakpointRule(string? Condition = null, BreakpointHitFilter? HitFilter = null,
    TracepointInfo? Tracepoint = null);
