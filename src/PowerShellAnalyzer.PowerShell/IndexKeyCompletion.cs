using System.Management.Automation.Language;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.PowerShell;

internal static class IndexKeyCompletion
{
    internal static bool OpensDirectSlot(string source, int caret)
    {
        if (caret < 1 || caret > source.Length || source[caret - 1] != '[' ||
            PowerShellScriptParseService.ParseGuardedEditorSource(source, out var tokens, out _) is not { } script ||
            !tokens.Any(token => token.Kind == TokenKind.LBracket && token.Extent.StartOffset == caret - 1))
        {
            return false;
        }

        // Only evaluate a direct variable on the new automatic gesture. A receiver chain can run a getter or indexer.
        return script.Find(node => node is IndexExpressionAst
            { Target: VariableExpressionAst { Splatted: false, VariablePath.IsVariable: true } } index &&
            TryGetBracket(source, index, out var bracket) && bracket == caret - 1 && IsEmptyIndex(source, index, bracket),
            searchNestedScriptBlocks: true) is not null;
    }

    internal static void EscapeLiteralKeys(string source, int caret, CompletionItem[] items, CancellationToken token)
    {
        if (!items.Any(NeedsEscaping) || PowerShellScriptParseService.ParseGuardedEditorSource(source, out _, out _) is not { } script)
        {
            return;
        }

        // The SDK uses a common replacement span; match it to the actual empty index or quoted index token.
        var start = items[0].ReplacementIndex;
        var length = items[0].ReplacementLength;
        if (start < 0 || start > caret || caret > source.Length || length < caret - start || length > source.Length - start ||
            script.Find(node => node is IndexExpressionAst index && TryGetBracket(source, index, out var bracket) &&
                (length == 0 && start == bracket + 1 && IsEmptyIndex(source, index, bracket) ||
                 length > 0 && index.Index is StringConstantExpressionAst
                     { StringConstantType: StringConstantType.SingleQuoted or StringConstantType.DoubleQuoted } literal &&
                 literal.Extent.StartOffset == start && literal.Extent.EndOffset == start + length),
                searchNestedScriptBlocks: true) is null)
        {
            return;
        }

        for (var i = 0; i < items.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            var item = items[i];
            if (item.ReplacementIndex == start && item.ReplacementLength == length && NeedsEscaping(item))
            {
                items[i] = item with { CompletionText = $"'{CodeGeneration.EscapeSingleQuotedStringContent(item.ListItemText)}'" };
            }
        }
    }

    private static bool NeedsEscaping(CompletionItem item) => item.Kind == CompletionKind.Property &&
        item.CompletionText is { Length: >= 2 } text && text[0] == '\'' && text[^1] == '\'' &&
        text.AsSpan(1, text.Length - 2).SequenceEqual(item.ListItemText) &&
        item.ListItemText.AsSpan().IndexOfAny("'\u2018\u2019\u201a\u201b") >= 0;

    private static bool TryGetBracket(string source, IndexExpressionAst index, out int bracket)
    {
        bracket = index.Target.Extent.EndOffset;
        return !index.NullConditional && bracket < source.Length && source[bracket] == '[';
    }

    private static bool IsEmptyIndex(string source, IndexExpressionAst index, int bracket)
    {
        if (index.Index is not ErrorExpressionAst error || error.Extent.StartOffset != bracket || error.Extent.EndOffset != bracket + 1)
        {
            return false;
        }

        var next = bracket + 1;
        while (next < source.Length && source[next] is ' ' or '\t')
        {
            next++;
        }
        return next == source.Length || source[next] is ']' or '\r' or '\n' or '|' or ';' or ')' or '}' ||
            next > bracket + 1 && source[next] == '#';
    }
}
