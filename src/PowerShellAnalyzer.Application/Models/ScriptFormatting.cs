namespace PowerShellAnalyzer.Application.Models;

public readonly record struct ScriptFormatSelection(int Start, int Length);

public sealed record ScriptWhitespaceEdit(int Offset, int Length, string Text);

public enum ScriptFormatStatus
{
    Formatted,
    AlreadyFormatted,
    InvalidSelection,
    InvalidSyntax,
    UnsupportedSource,
    TooLarge
}

public sealed record ScriptFormatResult(ScriptFormatStatus Status, IReadOnlyList<ScriptWhitespaceEdit> Edits);
