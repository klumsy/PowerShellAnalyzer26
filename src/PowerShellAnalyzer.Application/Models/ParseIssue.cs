namespace PowerShellAnalyzer.Application.Models;

public sealed record ParseIssue(
    string Message,
    int Line,
    int Column,
    string? ExtentText,
    int StartOffset,
    int EndOffset);
