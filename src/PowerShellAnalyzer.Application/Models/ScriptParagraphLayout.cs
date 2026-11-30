namespace PowerShellAnalyzer.Application.Models;

public readonly record struct ScriptLineSpan(int First, int Last);

public sealed record ScriptParagraphLayout(
    IReadOnlyList<ScriptLineSpan> Statements,
    IReadOnlyList<ScriptLineSpan> MultilineComments,
    IReadOnlyList<ScriptLineSpan> Errors);

public enum ParagraphResolutionKind { None, Ready, NeedsParse, Invalid }

public readonly record struct ParagraphResolution(ParagraphResolutionKind Kind, string? ScriptText = null);
