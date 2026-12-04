namespace PowerShellAnalyzer.Application.Models;

public sealed record ScriptParseResult(
    IReadOnlyList<ParseIssue> Issues,
    IReadOnlyList<ScriptFold> Folds,
    bool HasIncompleteInput)
{
    public bool IsSyntaxOnly { get; init; }
    public ScriptParagraphLayout? ParagraphLayout { get; init; }
    public IReadOnlyList<SourceSymbol> DocumentSymbols { get; init; } = [];
}

public enum ScriptFoldKind { Region, Block, Hashtable }

// Offsets use the parser's UTF-16 coordinates, with an exclusive end.
public sealed record ScriptFold(int StartOffset, int EndOffset, ScriptFoldKind Kind, string Title);
