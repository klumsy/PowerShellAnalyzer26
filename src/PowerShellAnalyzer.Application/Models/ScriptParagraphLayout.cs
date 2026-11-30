namespace PowerShellAnalyzer.Application.Models;

public readonly record struct ScriptLineSpan(int First, int Last);

public record ScriptParagraphLayout(
    IReadOnlyList<ScriptLineSpan> Statements,
    IReadOnlyList<ScriptLineSpan> MultilineComments,
    IReadOnlyList<ScriptLineSpan> Errors);

public enum ParagraphResolutionKind { None, Ready, NeedsParse, Invalid }

public interface IParagraphInvocationPlan { }

public readonly record struct ParagraphResolution(ParagraphResolutionKind Kind, string? ScriptText = null,
    IParagraphInvocationPlan? InvocationPlan = null);
