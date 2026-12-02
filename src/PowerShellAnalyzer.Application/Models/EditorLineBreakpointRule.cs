namespace PowerShellAnalyzer.Application.Models;

public sealed record EditorLineBreakpointRule(string? Condition = null, BreakpointHitFilter? HitFilter = null,
    TracepointInfo? Tracepoint = null, int Column = 0);

public sealed record StatementBreakpointPosition(int Line, int Column, int MarkerLength);
