namespace PowerShellAnalyzer.Application.Models;

public sealed record ParseIssue(
    string Message,
    int Line,
    int Column,
    string? ExtentText,
    int StartOffset,
    int EndOffset)
{
    public string? RuleId { get; init; }
    public string? RuleSeverity { get; init; }
    public ScriptRuleCorrection? Correction { get; init; }
}

public sealed record ScriptRuleCorrection(int Offset, string Before, string After, string Description);
