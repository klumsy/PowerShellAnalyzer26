using System.Management.Automation.Language;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.PowerShell;

internal static class LineCommentHelpCompletion
{
    // Null means the normal completion path owns this input. An empty array means
    // the line was considered for help but there is no valid completion.
    public static CompletionItem[]? Complete(string text, int caret, Func<string, int, CompletionItem[]> complete)
    {
        if (caret <= 0 || caret > text.Length)
        {
            return null;
        }

        var lineStart = caret;
        while (lineStart > 0 && text[lineStart - 1] is not ('\r' or '\n'))
        {
            lineStart--;
        }

        var line = text.AsSpan(lineStart, caret - lineStart).TrimStart();
        if (line.IsEmpty || line[0] != '#')
        {
            return null;
        }

        var directive = line.TrimStart('#').TrimStart();
        if (directive.IsEmpty || directive[0] != '.')
        {
            return null;
        }

        var keywordStart = caret - directive.Length + 1;
        // This includes GetHelpContent, which can reparse an AST to associate comments.
        return CommandSignatureContext.WithIsolatedDynamicKeywords(() => CompleteDirective(text, caret, keywordStart, complete));
    }

    private static CompletionItem[]? CompleteDirective(string text, int caret, int keywordStart,
        Func<string, int, CompletionItem[]> complete)
    {
        Parser.ParseInput(text, out var tokens, out _);
        var index = Array.FindIndex(tokens, token =>
            token.Extent.StartOffset <= caret - 1 && token.Extent.EndOffset >= caret);
        if (index < 0 || !IsStandaloneLineComment(tokens[index]))
        {
            return null;
        }

        var extent = tokens[index].Extent;
        var lineEnd = extent.EndOffset;
        var keywordEnd = keywordStart;
        while (keywordEnd < lineEnd && char.IsAsciiLetter(text[keywordEnd]))
        {
            keywordEnd++;
        }

        var isKeyword = caret <= keywordEnd;
        if (!isKeyword && (keywordEnd == lineEnd || !char.IsWhiteSpace(text[keywordEnd]) ||
            !text.AsSpan(keywordStart, keywordEnd - keywordStart).Equals("PARAMETER", StringComparison.OrdinalIgnoreCase)))
        {
            return [];
        }

        var nameStart = keywordEnd;
        var nameEnd = keywordEnd;
        if (!isKeyword)
        {
            while (nameStart < lineEnd && char.IsWhiteSpace(text[nameStart]))
            {
                nameStart++;
            }

            // In a blank argument slot, insert at the caret and preserve any trailing whitespace.
            if (nameStart == lineEnd)
            {
                nameStart = caret;
            }

            nameEnd = nameStart;
            while (nameEnd < lineEnd && (char.IsLetterOrDigit(text[nameEnd]) || text[nameEnd] is '_' or '-'))
            {
                nameEnd++;
            }

            if (caret < nameStart || caret > nameEnd || (nameEnd < lineEnd && !char.IsWhiteSpace(text[nameEnd])))
            {
                return [];
            }
        }

        var (help, parameters) = FindHelpOwner(text, extent);
        if (help is null)
        {
            return [];
        }

        if (isKeyword)
        {
            return CompleteKeyword(text, caret, tokens, index, keywordStart, keywordEnd, complete);
        }

        // The SDK's block-comment argument span can include unrelated trailing text.
        // Use the declared parameters of the actual Get-Help owner and only edit the name.
        var prefix = text[nameStart..caret];
        var current = text[nameStart..nameEnd];
        return parameters?
            .Select(parameter => parameter.Name.VariablePath.UserPath)
            .Where(name => name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) &&
                (name.Equals(current, StringComparison.OrdinalIgnoreCase) || !help.Parameters.ContainsKey(name.ToUpperInvariant())))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(name => new CompletionItem(name, name, name, nameStart, nameEnd - nameStart, CompletionKind.Text))
            .ToArray() ?? [];
    }

    private static (CommentHelpInfo? Help, IReadOnlyList<ParameterAst>? Parameters) FindHelpOwner(string text, IScriptExtent comment)
    {
        // Ask PowerShell's help parser to associate a valid, uniquely marked directive.
        // Probe only the active line so preceding prose and placement rules still apply.
        var marker = $"PsaHelpCursor_{Guid.NewGuid():N}";
        var example = $"# .EXAMPLE\n# {marker}";
        var probe = string.Concat(text.AsSpan(0, comment.StartOffset), example, text.AsSpan(comment.EndOffset));
        var script = Parser.ParseInput(probe, out var tokens, out _);
        var before = Array.FindLast(tokens, token => IsCode(token) && token.Extent.EndOffset <= comment.StartOffset);
        var after = Array.Find(tokens, token => IsCode(token) && token.Extent.StartOffset >= comment.StartOffset + example.Length);

        // Check following declarations, enclosing functions, and a function whose body
        // currently ends at the last code token because its closing brace is still being typed.
        var functions = script.FindAll(ast => ast is FunctionDefinitionAst function &&
            (function.Extent.StartOffset == after?.Extent.StartOffset ||
             (function.Body.Extent.StartOffset < comment.StartOffset &&
              function.Body.Extent.EndOffset >= before?.Extent.EndOffset)), searchNestedScriptBlocks: true)
            .Cast<FunctionDefinitionAst>()
            .OrderByDescending(function => function.Extent.StartOffset);
        var tokenCache = new Dictionary<Ast, Token[]> { [script] = tokens };
        foreach (var function in functions)
        {
            var help = function.GetHelpContent(tokenCache);
            if (HasMarker(help))
            {
                return (help, function.Parameters is { Count: > 0 } ? function.Parameters : function.Body.ParamBlock?.Parameters);
            }
        }

        var scriptHelp = script.GetHelpContent();
        return HasMarker(scriptHelp) ? (scriptHelp, script.ParamBlock?.Parameters) : (null, null);

        bool HasMarker(CommentHelpInfo? help) =>
            help?.Examples?.Any(exampleText => exampleText.AsSpan().TrimStart().StartsWith(marker, StringComparison.Ordinal)) == true;
    }

    private static CompletionItem[] CompleteKeyword(
        string text, int caret, Token[] tokens, int index, int start, int end, Func<string, int, CompletionItem[]> complete)
    {
        const string opener = "<#\n";
        var first = index;
        var last = index;
        while (first >= 2 && tokens[first - 1].Kind == TokenKind.NewLine && IsStandaloneLineComment(tokens[first - 2]))
        {
            first -= 2;
        }

        while (last + 2 < tokens.Length && tokens[last + 1].Kind == TokenKind.NewLine && IsStandaloneLineComment(tokens[last + 2]))
        {
            last += 2;
        }

        var blockStart = tokens[first].Extent.StartOffset;
        var block = text.AsSpan(blockStart, tokens[last].Extent.EndOffset - blockStart).ToArray();
        for (var i = first; i <= last; i += 2)
        {
            var hash = tokens[i].Extent.StartOffset - blockStart;
            while (hash < block.Length && block[hash] == '#')
            {
                block[hash++] = ' ';
            }
        }

        for (var i = 0; i < block.Length; i++)
        {
            // Neither a literal #> in help prose nor a lone CR should change the SDK's line/span mapping.
            if (i > 0 && block[i - 1] == '#' && block[i] == '>')
            {
                block[i] = ' ';
            }
            else if (block[i] == '\r' && (i + 1 == block.Length || block[i + 1] != '\n'))
            {
                block[i] = '\n';
            }
        }

        var shift = opener.Length - blockStart;
        return complete(opener + new string(block) + "\n#>", caret + shift)
            .Where(item => item.Kind == CompletionKind.Keyword &&
                item.ReplacementIndex == start + shift && item.ReplacementLength == end - start)
            .Select(item => item with { ReplacementIndex = start })
            .ToArray();
    }

    private static bool IsStandaloneLineComment(Token token) =>
        token.Kind == TokenKind.Comment && token.Text[0] == '#' &&
        token.Extent.StartScriptPosition.Line.AsSpan(0, token.Extent.StartColumnNumber - 1).Trim().IsEmpty;

    private static bool IsCode(Token token) => token.Kind is not (TokenKind.Comment or TokenKind.NewLine or TokenKind.EndOfInput);
}
