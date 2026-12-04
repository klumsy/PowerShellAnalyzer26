using System.Management.Automation.Language;
using System.Text.RegularExpressions;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.PowerShell;

public sealed class WorkspaceSymbolParser : IWorkspaceSymbolParser
{
    private static readonly Regex SimpleDirective = new(
        """^(?:using[ \t]+(?:module|assembly)[ \t]+(?:[a-z0-9_./\\:-]+|'[a-z0-9_ ./\\:-]+'|"[a-z0-9_ ./\\:-]+")|#requires[ \t]+-[a-z0-9_\. \t-]+)$""",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    public IReadOnlyList<SourceSymbol>? Parse(string source, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var masked = MaskSimplePreambleDirectives(source);
        if (masked.Contains("#requires", StringComparison.OrdinalIgnoreCase) ||
            CommandSignatureContext.MayDiscoverFromKeyword(masked) ||
            CommandSignatureContext.MayProbeAssembly(masked, allowUnqualifiedTypeLists: true) ||
            CommandSignatureContext.ParseWithIsolatedDynamicKeywords(masked, out var tokens, out var errors) is not { } script)
            return null;

        return Project(source, script, tokens, errors, cancellationToken);
    }

    internal static IReadOnlyList<SourceSymbol> Project(string source, ScriptBlockAst script, Token[] tokens,
        ParseError[] errors, CancellationToken cancellationToken)
    {
        var symbols = new List<SourceSymbol>();
        var regions = new Stack<int>();
        var tokenByOffset = new Dictionary<int, int>();
        for (var index = 0; index < tokens.Length; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var token = tokens[index];
            tokenByOffset.TryAdd(token.Extent.StartOffset, index);
            if (token.Kind == TokenKind.Comment)
                AddRegion(token);
        }

        foreach (var node in script.FindAll(ast => ast is FunctionDefinitionAst or TypeDefinitionAst or FunctionMemberAst, true))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!tokenByOffset.TryGetValue(node.Extent.StartOffset, out var index))
                continue;
            switch (node)
            {
                case FunctionDefinitionAst { IsWorkflow: false, Parent: not FunctionMemberAst } function
                    when tokens[index].Kind is TokenKind.Function or TokenKind.Filter:
                    AddName(NextToken(index), function.Name, function.IsFilter ? SourceSymbolKind.Filter : SourceSymbolKind.Function, function.Extent);
                    break;
                case TypeDefinitionAst type when (type.IsClass || type.IsEnum) && tokens[index].Kind is TokenKind.Class or TokenKind.Enum:
                    AddName(NextToken(index), type.Name, type.IsClass ? SourceSymbolKind.Class : SourceSymbolKind.Enum, type.Extent);
                    break;
                case FunctionMemberAst { Parent: TypeDefinitionAst owner } method:
                    for (var cursor = index; cursor + 1 < tokens.Length && tokens[cursor].Extent.StartOffset < method.Body.Extent.StartOffset; cursor++)
                    {
                        if (tokens[cursor].Text.Equals(method.Name, StringComparison.OrdinalIgnoreCase) &&
                            NextToken(cursor) is { Kind: TokenKind.LParen } &&
                            AddName(tokens[cursor], method.Name, SourceSymbolKind.Method, method.Extent, owner.Name))
                            break;
                    }
                    break;
            }
        }
        return symbols;

        Token? NextToken(int index)
        {
            for (var cursor = index + 1; cursor < tokens.Length; cursor++)
            {
                if (tokens[cursor].Kind is not (TokenKind.Comment or TokenKind.NewLine or TokenKind.LineContinuation))
                    return tokens[cursor];
            }
            return null;
        }

        bool AddName(Token? token, string name, SourceSymbolKind kind, IScriptExtent scope, string? container = null)
        {
            if (token is null || name.Length == 0 || token.Text != name ||
                errors.Any(error => error.Extent.StartOffset < token.Extent.EndOffset &&
                    error.Extent.EndOffset > token.Extent.StartOffset))
                return false;
            var extent = token.Extent;
            symbols.Add(new(name, kind, container, extent.StartOffset, extent.StartLineNumber, extent.StartColumnNumber)
            {
                ScopeStart = scope.StartOffset,
                ScopeEnd = scope.EndOffset
            });
            return true;
        }

        void AddRegion(Token token)
        {
            var text = token.Text.AsSpan();
            var extent = token.Extent;
            const string start = "#region", end = "#endregion";
            var opens = IsMarker(text, start);
            if ((!opens && !IsMarker(text, end)) ||
                !source.AsSpan(extent.StartOffset - extent.StartColumnNumber + 1, extent.StartColumnNumber - 1).Trim().IsEmpty)
                return;
            if (!opens)
            {
                if (regions.TryPop(out var region))
                    symbols[region] = symbols[region] with { ScopeEnd = extent.EndOffset };
                return;
            }
            var name = text[start.Length..].Trim();
            regions.Push(symbols.Count);
            symbols.Add(new(name.IsEmpty ? "Region" : name.ToString(), SourceSymbolKind.Region, null,
                extent.StartOffset, extent.StartLineNumber, extent.StartColumnNumber) { ScopeEnd = extent.EndOffset });
        }

        static bool IsMarker(ReadOnlySpan<char> text, string marker) =>
            text.StartsWith(marker, StringComparison.OrdinalIgnoreCase) &&
            (text.Length == marker.Length || char.IsWhiteSpace(text[marker.Length]));
    }

    // Blank only complete, simple preamble lines. Keep the exact offsets, and run
    // the discovery guards again on the resulting source. Never parse the imports.
    private static string MaskSimplePreambleDirectives(string source)
    {
        char[]? masked = null;
        for (var start = 0; start < source.Length;)
        {
            var newline = source.IndexOfAny(['\r', '\n'], start);
            var end = newline < 0 ? source.Length : newline;
            var line = source.AsSpan(start, end - start).Trim();
            if (SimpleDirective.IsMatch(line))
            {
                masked ??= source.ToCharArray();
                masked.AsSpan(start, end - start).Fill(' ');
            }
            else if (!line.IsEmpty && (line[0] != '#' || line.StartsWith("#requires", StringComparison.OrdinalIgnoreCase)))
            {
                break;
            }
            start = end + 1;
        }
        return masked is null ? source : new string(masked);
    }
}
