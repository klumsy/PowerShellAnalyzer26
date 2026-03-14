namespace PowerShellAnalyzer.Application.Models;

public sealed record BreakpointInfo(
    int Id,
    string Path,
    int Line,
    int Column,
    bool Enabled);
