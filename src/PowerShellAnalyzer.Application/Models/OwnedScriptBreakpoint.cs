namespace PowerShellAnalyzer.Application.Models;

// A breakpoint scoped to the launch's verified saved source, without an originating native ID or count.
public sealed record OwnedScriptBreakpoint(int Line, BreakpointHitFilter? HitFilter = null, string? Condition = null,
    TracepointInfo? Tracepoint = null)
{
    public BreakpointKind Kind { get; init; } = BreakpointKind.Line;
    public string? Target { get; init; }
    public VariableBreakpointAccess? Access { get; init; }

    public string LocationLabel => Kind switch
    {
        BreakpointKind.Command => $"command {Target}",
        BreakpointKind.Variable => $"variable {Target} ({Access})",
        _ => $"line {Line}"
    };
}
