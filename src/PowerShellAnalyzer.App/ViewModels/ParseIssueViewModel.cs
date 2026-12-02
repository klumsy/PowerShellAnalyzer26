using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed class ParseIssueViewModel(ParseIssue issue)
{
    public string Message => issue.Message;
    public string? RuleId => issue.RuleId;
    public string? RuleSeverity => issue.RuleSeverity;
    public ScriptRuleCorrection? Correction => issue.Correction;

    public int Line => issue.Line;

    public int Column => issue.Column;

    public int StartOffset => issue.StartOffset;

    public int EndOffset => issue.EndOffset;

    public string DisplayText => $"Ln {Line}, Col {Column}: {Message}";
}
