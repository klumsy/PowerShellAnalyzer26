namespace PowerShellAnalyzer.Application.Models;

// A witnessed line in the launch's saved source, without an originating native ID or count.
public sealed record OwnedScriptBreakpoint(int Line, BreakpointHitFilter? HitFilter = null, string? Condition = null,
    TracepointInfo? Tracepoint = null);
