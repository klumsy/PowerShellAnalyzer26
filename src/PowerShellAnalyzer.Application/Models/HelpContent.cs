namespace PowerShellAnalyzer.Application.Models;

public sealed record HelpContent(
    string CommandName,
    string Synopsis,
    string RichHtmlText,
    string FullText,
    string DetailedText,
    string ConciseText,
    string ExamplesText);
