namespace PowerShellAnalyzer.Application.Models;

public sealed record BreakpointInfo(
    int Id,
    string Path,
    int Line,
    int Column,
    bool Enabled)
{
    public string? Condition { get; init; }

    public bool HasCustomAction { get; init; }

    public bool IsBindingSuppressed { get; init; }
}
