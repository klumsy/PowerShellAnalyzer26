using System.Management.Automation.Language;

namespace PowerShellAnalyzer.PowerShell;

internal static class SignatureTokenStream
{
    internal static IReadOnlyList<Token> At(IReadOnlyList<Token> tokens, int offset)
    {
        // Expandable strings carry a separate token stream with original source offsets.
        // Keep other strings opaque so commas and parentheses in their text do not bind arguments.
        while (true)
        {
            IReadOnlyList<Token>? inner = null;
            foreach (var token in tokens)
            {
                if (token.Extent.StartOffset >= offset) break;
                if (token is StringExpandableToken { NestedTokens: { Count: > 0 } nested } &&
                    offset < token.Extent.EndOffset)
                {
                    inner = nested;
                    break;
                }
            }
            if (inner is null) return tokens;
            tokens = inner;
        }
    }

    internal static bool IsInComment(IReadOnlyList<Token> tokens, int caret) => At(tokens, caret)
        .Any(token => token.Kind == TokenKind.Comment && token.Extent.StartOffset <= caret && caret <= token.Extent.EndOffset);
}
