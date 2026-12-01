using System.Management.Automation.Language;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.PowerShell;

internal static class DelimiterMatching
{
    public static ScriptDelimiterMatch? Find(string source, int caret, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if ((uint)caret > (uint)source.Length ||
            PowerShellScriptParseService.ParseGuardedEditorSource(source, out var tokens, out _) is null)
        {
            return null;
        }

        var onDelimiter = false;
        ScriptDelimiterMatch? on = null, before = null;
        Visit(tokens);
        return onDelimiter ? on : before;

        void Visit(IEnumerable<Token> stream)
        {
            var openings = new Stack<(Token Token, TokenKind Closing)>();
            foreach (var token in stream)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var extent = token.Extent;
                if (token is StringExpandableToken { NestedTokens: { Count: > 0 } nested } &&
                    extent.StartOffset <= caret && caret <= extent.EndOffset)
                {
                    // Interpolation is its own token stream; literal text cannot close an outer pair.
                    Visit(nested);
                }

                var closing = token.Kind switch
                {
                    TokenKind.LCurly or TokenKind.AtCurly => TokenKind.RCurly,
                    TokenKind.LParen or TokenKind.AtParen or TokenKind.DollarParen => TokenKind.RParen,
                    TokenKind.LBracket or TokenKind.QuestionLBracket => TokenKind.RBracket,
                    _ => TokenKind.Unknown
                };
                if (closing == TokenKind.Unknown && token.Kind is not (TokenKind.RCurly or TokenKind.RParen or TokenKind.RBracket))
                {
                    continue;
                }
                if (extent.StartOffset >= extent.EndOffset || extent.EndOffset > source.Length)
                {
                    continue;
                }

                onDelimiter |= ContainsCaret(extent);
                if (closing != TokenKind.Unknown)
                {
                    openings.Push((token, closing));
                }
                else if (openings.TryPop(out var open))
                {
                    if (open.Closing != token.Kind)
                    {
                        openings.Clear();
                        continue;
                    }

                    var start = open.Token.Extent;
                    if (ContainsCaret(start) || ContainsCaret(extent))
                    {
                        on = new(start.StartOffset, extent.StartOffset, extent.EndOffset, ContainsCaret(start));
                    }
                    else if (start.EndOffset == caret || extent.EndOffset == caret)
                    {
                        before = new(start.StartOffset, extent.StartOffset, extent.EndOffset, start.EndOffset == caret);
                    }
                }
            }
        }

        bool ContainsCaret(IScriptExtent extent) => extent.StartOffset <= caret && caret < extent.EndOffset;
    }
}
