using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed class ParseIssueViewModel(ParseIssue issue)
{
    public string Message => issue.Message;

    public int Line => issue.Line;

    public int Column => issue.Column;

    public int StartOffset => issue.StartOffset;

    public int EndOffset => issue.EndOffset;

    public string DisplayText => $"Ln {Line}, Col {Column}: {Message}";
}
