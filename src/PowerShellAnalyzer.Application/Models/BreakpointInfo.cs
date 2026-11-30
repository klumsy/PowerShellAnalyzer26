namespace PowerShellAnalyzer.Application.Models;

public sealed record BreakpointInfo(
    int Id,
    string Path,
    int Line,
    int Column,
    bool Enabled)
{
    public BreakpointKind Kind { get; init; } = BreakpointKind.Line;

    public string? Target { get; init; }

    public VariableBreakpointAccess? Access { get; init; }

    public int HitCount { get; init; }

    public string? Condition { get; init; }

    public BreakpointHitFilter? HitFilter { get; init; }

    public TracepointInfo? Tracepoint { get; init; }

    public bool HasCustomAction { get; init; }

    public bool IsWorkspaceOwned { get; init; }

    public bool IsBindingSuppressed { get; init; }

    public bool IsMuted { get; init; }
}
