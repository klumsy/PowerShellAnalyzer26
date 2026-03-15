namespace PowerShellAnalyzer.Application.Models;

public sealed record XmlPresentationResult(
    string Text,
    bool IsWellFormed,
    string? ErrorMessage);
