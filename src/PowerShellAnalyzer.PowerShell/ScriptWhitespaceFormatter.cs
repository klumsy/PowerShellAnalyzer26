using System.Management.Automation.Language;
using System.Text;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.PowerShell;

internal static class ScriptWhitespaceFormatter
{
    internal const int CharacterLimit = 500_000;
    private const int IndentWidth = 4;
    private const int MaximumIndentLevels = 64;
    private static readonly string[] Indentation = Enumerable.Range(0, MaximumIndentLevels + 1)
        .Select(level => new string(' ', level * IndentWidth)).ToArray();

    internal static ScriptFormatResult Format(string source, ScriptFormatSelection? selection, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (source.Length > CharacterLimit) return new(ScriptFormatStatus.TooLarge, []);
        if (selection is { } range && (range.Start < 0 || range.Length <= 0 || range.Start > source.Length - range.Length))
            return new(ScriptFormatStatus.InvalidSelection, []);
        if (!TryParse(source, token, out var original, out var errors)) return new(ScriptFormatStatus.UnsupportedSource, []);
        if (errors.Length != 0) return new(ScriptFormatStatus.InvalidSyntax, []);

        var edits = Collect(source, original!, selection, token);
        if (edits.Count == 0) return new(ScriptFormatStatus.AlreadyFormatted, []);
        if (source.Length + edits.Sum(edit => (long)edit.Text.Length - edit.Length) > CharacterLimit)
            return new(ScriptFormatStatus.TooLarge, []);
        var candidate = Apply(source, edits);
        if (!TryParse(candidate, token, out var updated, out errors) || errors.Length != 0 || !SameSyntax(original!, updated!, token))
            return new(ScriptFormatStatus.UnsupportedSource, []);
        return new(ScriptFormatStatus.Formatted, edits.AsReadOnly());
    }

    private static bool TryParse(string source, CancellationToken token, out Syntax? syntax, out ParseError[] errors)
    {
        var masked = PowerShellScriptParseService.MaskWorkspaceModulePreamble(source);
        if (!PowerShellScriptParseService.CanParseGuardedEditorSource(masked))
            masked = SyntaxOnlyDependencyPreamble.ReadSyntaxOnly(masked, token)?.Text ?? masked;
        token.ThrowIfCancellationRequested();
        var ast = PowerShellScriptParseService.ParseGuardedEditorSource(masked, out var tokens, out errors);
        syntax = ast is null ? null : new(masked, ast, tokens.Where(item => item.Kind != TokenKind.EndOfInput).ToArray());
        return syntax is not null;
    }

    private static List<ScriptWhitespaceEdit> Collect(string source, Syntax syntax, ScriptFormatSelection? selection, CancellationToken token)
    {
        var operators = syntax.Ast.FindAll(node => node is BinaryExpressionAst or AssignmentStatementAst, true)
            .Select(node => node is BinaryExpressionAst binary ? binary.ErrorPosition.StartOffset :
                ((AssignmentStatementAst)node).ErrorPosition.StartOffset).ToHashSet();
        var edits = new List<ScriptWhitespaceEdit>();
        var tokens = syntax.Tokens;
        var tokenIndex = 0;
        var depth = 0;
        var continuation = false;
        for (var line = 0; line < source.Length;)
        {
            token.ThrowIfCancellationRequested();
            var newline = source.AsSpan(line).IndexOfAny('\r', '\n');
            var end = newline < 0 ? source.Length : line + newline;
            var after = end == source.Length ? end : end + (source[end] == '\r' && end + 1 < source.Length && source[end + 1] == '\n' ? 2 : 1);
            while (tokenIndex < tokens.Length && tokens[tokenIndex].Extent.EndOffset <= line) tokenIndex++;
            var startToken = tokenIndex;
            var lastToken = startToken;
            while (lastToken < tokens.Length && tokens[lastToken].Extent.StartOffset < end) lastToken++;
            var frozen = !source.AsSpan(line, end - line).SequenceEqual(syntax.Text.AsSpan(line, end - line));
            var selected = selection is not { } region || line < region.Start + region.Length && after > region.Start;
            var protectedStart = startToken < lastToken && tokens[startToken].Extent.StartOffset < line;
            var previous = continuation;
            Token? lastCodeToken = null;
            for (var index = startToken; index < lastToken; index++)
            {
                var current = tokens[index];
                if (current.Extent.StartOffset < line) continue;
                if (current.Kind != TokenKind.Comment) lastCodeToken = current;
            }

            if (!frozen && selected)
            {
                var first = line;
                while (first < end && source[first] is ' ' or '\t') first++;
                if (!protectedStart && first < end)
                {
                    var closing = 0;
                    for (var index = startToken; index < lastToken && IsClosing(tokens[index].Kind); index++) closing++;
                    var leadingPipe = first < end && startToken < lastToken && tokens[startToken].Kind == TokenKind.Pipe;
                    var level = Math.Clamp(depth - closing + (closing == 0 && (previous || leadingPipe) ? 1 : 0), 0, MaximumIndentLevels);
                    Add(line, first, Indentation[level]);
                }

                for (var index = startToken + 1; index < lastToken; index++)
                {
                    var left = tokens[index - 1];
                    var right = tokens[index];
                    var from = left.Extent.EndOffset;
                    var to = right.Extent.StartOffset;
                    if (from < line || to > end || from > to || left.Kind == TokenKind.LineContinuation ||
                        left.Kind == TokenKind.NewLine || right.Kind == TokenKind.NewLine || !HasSpace(left, right, operators)) continue;
                    Add(from, to, " ");
                }

                var trailing = end;
                while (trailing > line && source[trailing - 1] is ' ' or '\t') trailing--;
                if (trailing < end && (lastToken == startToken || tokens[lastToken - 1].Extent.EndOffset <= trailing) &&
                    (trailing == line || source[trailing - 1] != '`')) Add(trailing, end, string.Empty);
            }

            for (var index = startToken; index < lastToken; index++)
            {
                var current = tokens[index];
                if (current.Extent.StartOffset < line) continue;
                if (IsOpening(current.Kind)) depth++;
                else if (IsClosing(current.Kind)) depth = Math.Max(0, depth - 1);
            }
            continuation = lastCodeToken is { Kind: TokenKind.Pipe or TokenKind.AndAnd or TokenKind.OrOr or TokenKind.LineContinuation };
            line = after;
        }
        return edits;

        void Add(int from, int to, string content)
        {
            var gap = source.AsSpan(from, to - from);
            if (gap.IndexOfAnyExcept(' ', '\t') < 0 && !gap.SequenceEqual(content))
                edits.Add(new(from, to - from, content));
        }
    }

    private static bool HasSpace(Token left, Token right, HashSet<int> operators)
    {
        var l = left.Kind;
        var r = right.Kind;
        if (r is TokenKind.Comma or TokenKind.Semi or TokenKind.LineContinuation || l == TokenKind.Comment) return false;
        if (l is TokenKind.Pipe or TokenKind.AndAnd or TokenKind.OrOr or TokenKind.Comma or TokenKind.Semi or TokenKind.In or TokenKind.Equals ||
            r is TokenKind.Pipe or TokenKind.AndAnd or TokenKind.OrOr or TokenKind.In or TokenKind.Equals ||
            operators.Contains(left.Extent.StartOffset) || operators.Contains(right.Extent.StartOffset)) return true;
        if (r == TokenKind.LParen && l is TokenKind.If or TokenKind.ElseIf or TokenKind.For or TokenKind.Foreach or TokenKind.While or TokenKind.Until or TokenKind.Switch)
            return true;
        if (r == TokenKind.LCurly && l is TokenKind.RParen or TokenKind.Identifier or TokenKind.Generic or TokenKind.Else or TokenKind.Try or
            TokenKind.Catch or TokenKind.Finally or TokenKind.Begin or TokenKind.Process or TokenKind.End or TokenKind.Clean or TokenKind.Do)
            return true;
        if (l == TokenKind.RCurly && r is TokenKind.Else or TokenKind.ElseIf or TokenKind.Catch or TokenKind.Finally) return true;
        return (l is TokenKind.LCurly or TokenKind.AtCurly || r == TokenKind.RCurly) && !(l == TokenKind.RCurly ||
            l is TokenKind.LCurly or TokenKind.AtCurly && r == TokenKind.RCurly);
    }

    private static bool IsOpening(TokenKind kind) => kind is TokenKind.LParen or TokenKind.AtParen or TokenKind.DollarParen or
        TokenKind.LCurly or TokenKind.AtCurly or TokenKind.LBracket or TokenKind.QuestionLBracket;
    private static bool IsClosing(TokenKind kind) => kind is TokenKind.RParen or TokenKind.RCurly or TokenKind.RBracket;

    private static string Apply(string source, IReadOnlyList<ScriptWhitespaceEdit> edits)
    {
        var result = new StringBuilder(source.Length);
        var offset = 0;
        foreach (var edit in edits)
        {
            result.Append(source.AsSpan(offset, edit.Offset - offset));
            result.Append(edit.Text);
            offset = edit.Offset + edit.Length;
        }
        return result.Append(source.AsSpan(offset)).ToString();
    }

    private static bool SameSyntax(Syntax original, Syntax candidate, CancellationToken token)
    {
        if (original.Tokens.Length != candidate.Tokens.Length) return false;
        for (var index = 0; index < original.Tokens.Length; index++)
        {
            var left = original.Tokens[index];
            var right = candidate.Tokens[index];
            if (left.Kind != right.Kind || left.Text != right.Text) return false;
        }

        // Token equality alone does not protect whitespace-sensitive command and member binding.
        // Match each AST node's type and covered tokens, ignoring only extent offsets in whitespace.
        var leftStarts = original.Tokens.Select(item => item.Extent.StartOffset).ToArray();
        var rightStarts = candidate.Tokens.Select(item => item.Extent.StartOffset).ToArray();
        var leftEnds = original.Tokens.Select(item => item.Extent.EndOffset).ToArray();
        var rightEnds = candidate.Tokens.Select(item => item.Extent.EndOffset).ToArray();
        using var a = original.Ast.FindAll(_ => true, true).GetEnumerator();
        using var b = candidate.Ast.FindAll(_ => true, true).GetEnumerator();
        while (a.MoveNext())
        {
            token.ThrowIfCancellationRequested();
            if (!b.MoveNext() || a.Current.GetType() != b.Current.GetType() ||
                Bound(leftStarts, a.Current.Extent.EndOffset, inclusive: true) != Bound(rightStarts, b.Current.Extent.EndOffset, inclusive: true) ||
                Bound(leftEnds, a.Current.Extent.StartOffset, inclusive: false) != Bound(rightEnds, b.Current.Extent.StartOffset, inclusive: false))
                return false;
        }
        return !b.MoveNext();
    }

    private static int Bound(int[] positions, int offset, bool inclusive)
    {
        var start = 0;
        var end = positions.Length;
        while (start < end)
        {
            var middle = start + (end - start) / 2;
            if (positions[middle] < offset || !inclusive && positions[middle] == offset) start = middle + 1;
            else end = middle;
        }
        return start;
    }

    private sealed record Syntax(string Text, ScriptBlockAst Ast, Token[] Tokens);
}
