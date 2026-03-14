namespace PowerShellAnalyzer.Application.Models;

public sealed record ParseIssue(
    string Message,
    int Line,
    int Column,
    string? ExtentText);
