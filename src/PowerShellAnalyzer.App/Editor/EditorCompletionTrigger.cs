using System.Management.Automation.Language;

namespace PowerShellAnalyzer.App.Editor;

internal static class EditorCompletionTrigger
{
    public static bool IsCandidate(char character) =>
        char.IsLetterOrDigit(character) || character is '_' or '-' or '$' or '.' or ':' or ' ' or '/' or '\\';

    public static bool IsEligible(string text, int caret)
    {
        var typedOffset = caret - 1;
        if (typedOffset < 0 || typedOffset >= text.Length)
        {
            return false;
        }

        var script = Parser.ParseInput(text, out var tokens, out _);
        var tokenAtEdit = FindTokenAtOffset(tokens, typedOffset);
        if (tokenAtEdit?.Kind == TokenKind.Comment)
        {
            return false;
        }

        return text[typedOffset] switch
        {
            ' ' => tokenAtEdit is null && OpensArgumentSlot(script, typedOffset),
            '/' or '\\' => IsCommandPath(script, tokenAtEdit, typedOffset),
            var character => IsCandidate(character)
        };
    }

    private static bool OpensArgumentSlot(ScriptBlockAst script, int offset) =>
        // Only the first space opening a slot, not whitespace inside or before existing arguments.
        script.Find(node => node is CommandAst command && command.CommandElements[^1].Extent.EndOffset == offset &&
            (command.CommandElements.Count == 1 || command.CommandElements[^1] is CommandParameterAst { Argument: null }),
            searchNestedScriptBlocks: true) is not null;

    private static bool IsCommandPath(ScriptBlockAst script, Token? token, int offset) =>
        token?.Kind is TokenKind.Generic or TokenKind.Identifier or TokenKind.StringLiteral or TokenKind.StringExpandable &&
        script.Find(node => node is StringConstantExpressionAst or ExpandableStringExpressionAst &&
            node.Parent is CommandAst or CommandParameterAst && ContainsOffset(node.Extent, offset),
            searchNestedScriptBlocks: true) is not null;

    private static Token? FindTokenAtOffset(IReadOnlyList<Token> tokens, int offset)
    {
        foreach (var token in tokens)
        {
            if (ContainsOffset(token.Extent, offset))
            {
                return token is StringExpandableToken { NestedTokens: { } nested }
                    ? FindTokenAtOffset(nested, offset) ?? token
                    : token;
            }
        }

        return null;
    }

    private static bool ContainsOffset(IScriptExtent extent, int offset) =>
        extent.StartOffset <= offset && offset < extent.EndOffset;
}
