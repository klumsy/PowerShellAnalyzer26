using System.Text;
using System.Management.Automation.Language;

namespace PowerShellAnalyzer.PowerShell;

internal sealed record PausedIndexKeySlice(PausedEditorMemberSlice.LocalReceiver? Receiver, int Start, int Length, string Prefix)
{
    internal static PausedIndexKeySlice? TryCreateOverlay(ScriptBlockAst script, string frozen, string draft, int caret, int line, int column)
    {
        if ((uint)caret > (uint)draft.Length)
        {
            return null;
        }

        PausedIndexKeySlice? match = null;
        var delta = draft.Length - frozen.Length;
        foreach (var index in FindIndices(script))
        {
            if (GetKeyStatement(index) is not { } statement || statement.StartLineNumber != line || statement.StartColumnNumber != column ||
                !TryGetQuotedSpan(frozen, index, out var start, out var end))
            {
                continue;
            }

            var draftEnd = end + delta;
            if (caret < start || caret > draftEnd ||
                !draft.AsSpan(0, start).SequenceEqual(frozen.AsSpan(0, start)) ||
                !draft.AsSpan(draftEnd).SequenceEqual(frozen.AsSpan(end)) ||
                !TryReadPrefix(draft.AsSpan(start, draftEnd - start), caret - start, out var prefix))
            {
                continue;
            }

            if (match is not null)
            {
                return null;
            }
            match = new(PausedEditorMemberSlice.TryReadLocalReceiver(frozen, index.Target), start, draftEnd - start, prefix);
        }
        return match;
    }

    internal static PausedIndexKeySlice? TryCreateConsoleSlot(string source, int caret)
    {
        if ((uint)caret > (uint)source.Length || !source.AsSpan(0, caret).Contains('[') ||
            PowerShellScriptParseService.ParseGuardedEditorSource(source, out _, out _) is not { } script)
        {
            return null;
        }

        foreach (var index in FindIndices(script))
        {
            if (IndexKeyCompletion.TryGetBracket(source, index, out var bracket) && caret == bracket + 1 &&
                IndexKeyCompletion.IsEmptyIndex(source, index, bracket))
            {
                return new(PausedEditorMemberSlice.TryReadLocalReceiver(source, index.Target), caret, 0, "");
            }
            if (TryGetQuotedSpan(source, index, out var start, out var end) && caret >= start && caret <= end)
            {
                // A recognized key slot with unsupported syntax must not fall back to a user completer.
                return TryReadPrefix(source.AsSpan(start, end - start), caret - start, out var prefix)
                    ? new(PausedEditorMemberSlice.TryReadLocalReceiver(source, index.Target), start, end - start, prefix)
                    : new(null, start, end - start, "");
            }
        }
        return null;
    }

    private static IEnumerable<IndexExpressionAst> FindIndices(ScriptBlockAst script) =>
        script.FindAll(static node => node is IndexExpressionAst, searchNestedScriptBlocks: true).OfType<IndexExpressionAst>();

    private static bool TryGetQuotedSpan(string source, IndexExpressionAst index, out int start, out int end)
    {
        start = index.Index.Extent.StartOffset;
        end = index.Index.Extent.EndOffset;
        var close = index.Extent.EndOffset - 1;
        return index.Index is StringConstantExpressionAst key && StoredDebuggerAccess.IsQuotedKey(key) &&
            IndexKeyCompletion.TryGetBracket(source, index, out var open) && open < start && end <= close && source[close] == ']' &&
            source.AsSpan(open + 1, start - open - 1).Trim(" \t").IsEmpty && source.AsSpan(end, close - end).Trim(" \t").IsEmpty;
    }

    private static IScriptExtent? GetKeyStatement(Ast node)
    {
        // Follow a key through a receiver chain or a parenthesized argument to the native statement.
        while (true)
        {
            switch (node.Parent)
            {
                case MemberExpressionAst member when ReferenceEquals(member.Expression, node):
                    node = member;
                    break;
                case IndexExpressionAst index when ReferenceEquals(index.Target, node):
                    node = index;
                    break;
                case CommandExpressionAst { Parent: PipelineAst parent } when parent.PipelineElements.Count == 1 &&
                    parent.Parent is ParenExpressionAst paren:
                    node = paren;
                    break;
                default:
                    return PausedEditorMemberSlice.GetStatement(node);
            }
        }
    }

    private static bool TryReadPrefix(ReadOnlySpan<char> literal, int caret, out string prefix)
    {
        prefix = "";
        if (literal.IsEmpty)
        {
            return true;
        }
        var quote = literal[0];
        if (literal.Length > 4096 || quote is not ('\'' or '"'))
        {
            return false;
        }

        var result = new StringBuilder();
        for (var i = 1; i < literal.Length; i++)
        {
            var ch = literal[i];
            if (ch is '\r' or '\n' or '\u2018' or '\u2019' or '\u201A' or '\u201B' or '\u201C' or '\u201D' or '\u201E' ||
                quote == '"' && ch is ('$' or '`'))
            {
                return false;
            }
            if (ch == quote)
            {
                if (i == literal.Length - 1)
                {
                    break;
                }
                if (literal[i + 1] != quote || caret == i + 1)
                {
                    return false;
                }
                i++;
            }
            if (i < caret)
            {
                result.Append(ch);
            }
        }
        prefix = result.ToString();
        return true;
    }
}
