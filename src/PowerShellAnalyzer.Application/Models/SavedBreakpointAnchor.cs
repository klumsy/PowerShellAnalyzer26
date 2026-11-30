namespace PowerShellAnalyzer.Application.Models;

public sealed record SavedBreakpointAnchor(
    string StatementHash,
    string? PreviousLineHash,
    string? NextLineHash,
    string SourceHash);
