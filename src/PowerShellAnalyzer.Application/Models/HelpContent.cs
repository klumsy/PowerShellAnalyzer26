namespace PowerShellAnalyzer.Application.Models;

public sealed record HelpContent(
    string CommandName,
    string Synopsis,
    string FullText,
    string DetailedText,
    string ConciseText,
    string ExamplesText);
