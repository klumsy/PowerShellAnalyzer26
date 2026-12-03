using System.Management.Automation;
using System.Management.Automation.Language;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.PowerShell;

internal static class IndexKeyCompletion
{
    internal static bool OpensDirectSlot(string source, int caret) => HasDirectSlot(source, caret, conditionalOnly: false);

    internal static CompletionItem[]? CompleteEmptyConditionalSlot(string source, int caret,
        Func<string, int, CompletionItem[]> complete, CancellationToken cancellationToken)
    {
        if (caret < 2 || caret > source.Length || !source.AsSpan(caret - 2, 2).SequenceEqual("?[") ||
            !HasDirectSlot(source, caret, conditionalOnly: true))
        {
            return null;
        }

        // The SDK treats an empty ?[ as a wildcard. Retain the preceding draft
        // for its key inference, but remove the operator's '?' only in the query.
        var probe = source.Remove(caret - 2, 1);
        var probeCaret = caret - 1;
        if (!HasDirectSlot(probe, probeCaret, conditionalOnly: false))
        {
            return [];
        }

        cancellationToken.ThrowIfCancellationRequested();
        CompletionItem[] candidates;
        try
        {
            candidates = CommandSignatureContext.WithIsolatedDynamicKeywords(() => complete(probe, probeCaret));
        }
        catch (WildcardPatternException)
        {
            // With no dictionary, even the ordinary empty index can fall back to a wildcard.
            return [];
        }

        var keys = new List<CompletionItem>(candidates.Length);
        foreach (var item in candidates)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (item is not { Kind: CompletionKind.Property, ReplacementLength: 0 } || item.ReplacementIndex != probeCaret)
            {
                continue;
            }

            var quoted = QuoteKey(item.ListItemText);
            if (item.CompletionText == quoted || item.CompletionText == $"'{item.ListItemText}'")
            {
                keys.Add(item with { ReplacementIndex = caret, CompletionText = quoted });
            }
        }
        return keys.ToArray();
    }

    private static bool HasDirectSlot(string source, int caret, bool conditionalOnly)
    {
        if (caret < 1 || caret > source.Length || source[caret - 1] != '[' ||
            PowerShellScriptParseService.ParseGuardedEditorSource(source, out var tokens, out _) is not { } script)
        {
            return false;
        }

        // Only admit direct variables. A receiver chain can run a getter or indexer.
        return script.Find(node => node is IndexExpressionAst
            { Target: VariableExpressionAst { Splatted: false, VariablePath.IsVariable: true } } index &&
            (!conditionalOnly || index.NullConditional) && TryGetBracket(source, index, out var bracket) &&
            bracket == caret - 1 && IsEmptyIndex(source, index, bracket) &&
            tokens.Any(token => token.Kind == (index.NullConditional ? TokenKind.QuestionLBracket : TokenKind.LBracket) &&
                token.Extent.StartOffset == index.Target.Extent.EndOffset && token.Extent.EndOffset == caret),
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
                items[i] = item with { CompletionText = QuoteKey(item.ListItemText) };
            }
        }
    }

    private static bool NeedsEscaping(CompletionItem item) => item.Kind == CompletionKind.Property &&
        item.CompletionText is { Length: >= 2 } text && text[0] == '\'' && text[^1] == '\'' &&
        text.AsSpan(1, text.Length - 2).SequenceEqual(item.ListItemText) &&
        item.ListItemText.AsSpan().IndexOfAny("'\u2018\u2019\u201a\u201b") >= 0;

    internal static bool TryGetBracket(string source, IndexExpressionAst index, out int bracket)
    {
        var start = index.Target.Extent.EndOffset;
        bracket = start + (index.NullConditional ? 1 : 0);
        return bracket < source.Length && source[bracket] == '[' && (!index.NullConditional || source[start] == '?');
    }

    internal static string QuoteKey(string key) => $"'{CodeGeneration.EscapeSingleQuotedStringContent(key)}'";

    internal static (int Start, int Length, string Prefix)? ReadLiteralSlot(
        string source, IndexExpressionAst index, int caret, ParseError[] errors)
    {
        if (!TryGetBracket(source, index, out var bracket)) return null;
        var start = bracket + 1;
        if (caret == start && IsEmptyIndex(source, index, bracket) &&
            errors is [{ ErrorId: "MissingArrayIndexExpression", Extent: { } missing }] &&
            missing.StartOffset == caret && missing.EndOffset == caret)
            return (start, 0, "");
        if (errors.Length != 0 || index.Index is not StringConstantExpressionAst literal ||
            literal.Extent.StartOffset != start || caret <= start || caret >= literal.Extent.EndOffset)
            return null;
        var prefix = source.AsSpan(start + 1, caret - start - 1);
        var end = literal.Extent.EndOffset;
        if (literal.StringConstantType == StringConstantType.SingleQuoted && source[start] == '\'' && source[end - 1] == '\'')
        {
            var decoded = prefix.ToString().Replace("''", "'", StringComparison.Ordinal);
            return literal.Value.StartsWith(decoded, StringComparison.Ordinal) ? (start, end - start, decoded) : null;
        }
        if (literal.StringConstantType == StringConstantType.DoubleQuoted && source[start] == '"' && source[end - 1] == '"' &&
            prefix.IndexOfAny('`', '"', '$') < 0 && literal.Value.AsSpan().StartsWith(prefix, StringComparison.Ordinal))
            return (start, end - start, prefix.ToString());
        return null;
    }

    internal static bool IsEmptyIndex(string source, IndexExpressionAst index, int bracket)
    {
        if (index.Index is not ErrorExpressionAst error || error.Extent.StartOffset != index.Target.Extent.EndOffset ||
            error.Extent.EndOffset != bracket + 1)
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
