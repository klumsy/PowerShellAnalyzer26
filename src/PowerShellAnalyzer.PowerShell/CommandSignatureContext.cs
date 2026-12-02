using System.Management.Automation;
using System.Management.Automation.Language;
using System.Text.RegularExpressions;

namespace PowerShellAnalyzer.PowerShell;

internal sealed record CommandSignatureContext(string InvocationName, CommandAst Command, int Caret,
    int? PendingArrayEnd, FunctionDefinitionAst? DraftFunction)
{
    internal bool PrefersLiveCommand => NeedsContextGuard(DraftFunction);

    // The public parser can inspect modules/assemblies or load DSC keywords. This is
    // intentionally conservative: it also rejects these spellings in comments/strings.
    // Using directives can separate the keywords with block comments or continuations.
    private static readonly Regex DiscoveryKeyword = new(
        @"(?:^|[^\p{L}\p{Nd}_])(?:(?<variableName>configuration)(?:$|[^\p{L}\p{Nd}_])|using(?:\s|<#[\s\S]*?#>|`(?:\r\n?|\n))+(?:module|assembly))",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    // The public parser runs symbol resolution over the entire buffer, not just the caret expression.
    // Be conservative about assembly-qualified type syntax; comments can split the tokens.
    internal static bool MayProbeAssembly(string source, bool allowUnqualifiedTypeLists = false)
    {
        if (!source.Contains(',') || !source.Contains('['))
        {
            return false;
        }

        var typeDepth = 0;
        for (var index = 0; index < source.Length; index++)
        {
            switch (source[index])
            {
                case '[' when allowUnqualifiedTypeLists && typeDepth == 0 &&
                    UnqualifiedTypeLiteral.TryFindEnd(source.AsSpan(index), out var end):
                    index += end;
                    break;
                case '[':
                    typeDepth++;
                    break;
                case ']' when typeDepth > 0:
                    typeDepth--;
                    break;
                case '(':
                    // A parenthesis starts attribute arguments, not a type name. A
                    // nested type literal within the arguments starts a new bracket.
                    typeDepth = 0;
                    break;
                case ',' when typeDepth > 0:
                    return true;
                case '#' or '`' when typeDepth > 0:
                    // Do not let comments or continuations disguise a separator.
                    return source.AsSpan(index).Contains(',');
            }
        }
        return false;
    }

    public static CommandSignatureContext? Find(string source, int caret, bool includeDraft)
    {
        if ((uint)caret > (uint)source.Length || MayDiscoverFromKeyword(source))
        {
            return null;
        }

        if (ParseWithIsolatedDynamicKeywords(source, out var tokens, out var errors) is not { } script)
        {
            return null;
        }
        if (tokens.Any(token => token.Kind == TokenKind.Comment &&
            token.Extent.StartOffset <= caret && caret <= token.Extent.EndOffset))
        {
            return null;
        }

        return FindCommand(source, caret, includeDraft, script, tokens, errors);
    }

    internal static (MethodSignatureContext? Method, CommandSignatureContext? Command) FindSignature(
        string source, int caret, bool includeDraft, bool allowLegacyCommandFallback = false, bool openingOnly = false)
    {
        if ((uint)caret > (uint)source.Length || openingOnly && (caret == 0 || source[caret - 1] != '(' ||
            source.Length > 131_072 || source.Contains("#requires", StringComparison.OrdinalIgnoreCase) ||
            !MethodSignatureContext.MayContainInvocation(source)) || MayDiscoverFromKeyword(source))
        {
            return default;
        }
        if (MayProbeAssembly(source, allowUnqualifiedTypeLists: true))
        {
            // Preserve idle live-command help for a rejected draft declaration without attempting method inference.
            return !openingOnly && allowLegacyCommandFallback && !MethodSignatureContext.MayContainInvocation(source)
                ? (null, Find(source, caret, includeDraft: false)) : default;
        }
        if (ParseWithIsolatedDynamicKeywords(source, out var tokens, out var errors) is not { } script ||
            tokens.Any(token => token.Kind == TokenKind.Comment && token.Extent.StartOffset <= caret && caret <= token.Extent.EndOffset))
        {
            return default;
        }

        var method = MethodSignatureContext.Find(source, caret, script, tokens, errors, includeDraft);
        if (openingOnly)
        {
            return method?.OpenEnd == caret ? (method, null) : default;
        }
        var command = FindCommand(source, caret, includeDraft, script, tokens, errors);
        // A cmdlet inside an argument's subexpression belongs to that argument, not to the outer method.
        return method is not null && (command is null || method.OpenEnd > command.Command.Extent.StartOffset)
            ? (method, null) : (null, command);
    }

    internal static ScriptBlockAst? ParseStaticDeclaration(string source)
    {
        if (!CanParseWithoutDiscovery(source))
        {
            return null;
        }
        var script = ParseWithIsolatedDynamicKeywords(source, out _, out var errors);
        return errors.Length == 0 ? script : null;
    }

    internal static bool CanParseWithoutDiscovery(string source) =>
        !MayDiscoverFromKeyword(source) && !MayProbeAssembly(source);

    internal static bool MayDiscoverFromKeyword(string source)
    {
        var verifiedThrough = 0;
        for (var match = DiscoveryKeyword.Match(source); match.Success;)
        {
            var word = match.Groups["variableName"];
            var dollar = word.Index - 1;
            var end = word.Index + word.Length;
            if (!word.Success || dollar < 0 || source[dollar] != '$' ||
                !StartsLiteralVariable(source, dollar) ||
                end < source.Length && source[end] is not (' ' or '\t' or '\r' or '\n' or '.' or ')' or '}' or ';' or ',' or '|') ||
                !ReachesOrdinaryCode(source.AsSpan(0, dollar), verifiedThrough))
            {
                return true;
            }

            // Rescan the trailing delimiter: it can also introduce a real discovery keyword.
            verifiedThrough = end;
            match = DiscoveryKeyword.Match(source, end);
        }
        return false;
    }

    private static bool StartsLiteralVariable(string source, int offset)
    {
        if (StartsOrdinaryToken(source.AsSpan(), offset))
        {
            return true;
        }

        // A simple bracketed type can abut the variable at an expression start.
        // Inside a command argument the same spelling can be a generic token.
        if (source[offset - 1] != ']')
        {
            return false;
        }
        var type = offset - 2;
        while (type >= 0 && (char.IsAsciiLetterOrDigit(source[type]) || source[type] is '.' or '_'))
        {
            type--;
        }
        if (type < 0 || source[type] != '[' || !char.IsAsciiLetter(source[type + 1]))
        {
            return false;
        }
        while (type > 0 && source[type - 1] is ' ' or '\t')
        {
            type--;
        }
        return type == 0 || source[type - 1] is '\r' or '\n' or '(' or '{' or ';';
    }

    private static bool StartsOrdinaryToken(ReadOnlySpan<char> source, int offset) =>
        offset == 0 || source[offset - 1] is ' ' or '\t' or '\r' or '\n' or '(' or '{' or ';' or ',' or '|';

    // A limited lexical proof, not a PowerShell parse. Only cross plain code, ordinary
    // line comments and simple quoted literals to reach the dollar in code context.
    private static bool ReachesOrdinaryCode(ReadOnlySpan<char> prefix, int cursor)
    {
        while (cursor < prefix.Length)
        {
            var start = cursor++;
            var ch = prefix[start];
            if (ch is not (>= ' ' and <= '~' or '\t' or '\r' or '\n') || ch == '`')
            {
                return false;
            }
            var rest = prefix[start..];
            if (rest.StartsWith("<#", StringComparison.Ordinal) || rest.StartsWith("${", StringComparison.Ordinal) ||
                rest.StartsWith("--%", StringComparison.Ordinal))
            {
                return false;
            }
            if (ch == '#')
            {
                var newline = rest.IndexOfAny('\r', '\n');
                if (newline < 0 || !StartsOrdinaryToken(prefix, start) || rest.StartsWith("#requires", StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }
                cursor = start + newline + 1;
            }
            else if (ch is '\'' or '"' && (!StartsOrdinaryToken(prefix, start) || !SkipOrdinaryQuotedLiteral(prefix, ch, ref cursor)))
            {
                return false;
            }
        }
        return true;
    }

    private static bool SkipOrdinaryQuotedLiteral(ReadOnlySpan<char> prefix, char quote, ref int cursor)
    {
        while (cursor < prefix.Length)
        {
            var ch = prefix[cursor++];
            if (ch == quote)
            {
                if (cursor == prefix.Length || prefix[cursor] != quote)
                {
                    return true;
                }
                cursor++;
            }
            else if (ch is not (>= ' ' and <= '~' or '\t') || quote == '"' && ch is '$' or '`')
            {
                return false;
            }
        }
        return false;
    }

    internal static ScriptBlockAst? ParseWithoutDiscovery(string source) =>
        ParseWithoutDiscovery(source, out _, out _);

    internal static ScriptBlockAst? ParseWithoutDiscovery(string source, out Token[] tokens, out ParseError[] errors)
    {
        if (CanParseWithoutDiscovery(source))
        {
            return ParseWithIsolatedDynamicKeywords(source, out tokens, out errors);
        }

        tokens = [];
        errors = [];
        return null;
    }

    internal static ScriptBlockAst? ParseWithIsolatedDynamicKeywords(string source, out Token[] tokens, out ParseError[] errors,
        string? fileName = null)
    {
        // Dynamic keyword callbacks are thread-local. Don't inherit them on pooled workers.
        DynamicKeyword.Push();
        try
        {
            return Parser.ParseInput(source, fileName, out tokens, out errors);
        }
        catch (ParseException)
        {
            tokens = [];
            errors = [];
            return null;
        }
        finally
        {
            DynamicKeyword.Pop();
        }
    }

    internal static T WithIsolatedDynamicKeywords<T>(Func<T> action)
    {
        DynamicKeyword.Push();
        try
        {
            return action();
        }
        finally
        {
            DynamicKeyword.Pop();
        }
    }

    private static CommandSignatureContext? FindCommand(string source, int caret, bool includeDraft, ScriptBlockAst script,
        Token[] tokens, ParseError[] errors)
    {
        // The parser reports a zero-width MissingExpression after an unfinished comma.
        // Whitespace (including a newline) still belongs to that array argument.
        var pendingArray = errors.FirstOrDefault(error => error.ErrorId == "MissingExpression" &&
            error.Extent.EndOffset > 0 && error.Extent.EndOffset <= caret &&
            source[error.Extent.EndOffset - 1] == ',' && source.AsSpan(error.Extent.EndOffset, caret - error.Extent.EndOffset).Trim().IsEmpty);
        var pendingArrayEnd = pendingArray?.Extent.EndOffset;

        // An outer command's extent includes entire argument expressions, including nested
        // commands and empty space inside their script blocks. Prefer the innermost context.
        var node = script.FindAll(static node => node is CommandAst or ScriptBlockExpressionAst or
                ParenExpressionAst or SubExpressionAst or ArrayExpressionAst or ScriptBlockAst,
                searchNestedScriptBlocks: true)
            .Where(node => ContainsCaret(node, source, caret, pendingArrayEnd))
            .OrderByDescending(static node => node.Extent.StartOffset)
            .ThenBy(static node => node.Extent.EndOffset)
            .ThenBy(static node => node is not CommandAst)
            .FirstOrDefault();

        if (node is not CommandAst command || command.InvocationOperator == TokenKind.Dot ||
            command.CommandElements[0] is not StringConstantExpressionAst name ||
            !IsCommandName(name.Value) ||
            command.Redirections.Any(redirection => redirection.Extent.StartOffset < caret &&
                caret <= redirection.Extent.EndOffset) ||
            command.CommandElements.Skip(1).Any(element => element.Extent.StartOffset <= caret &&
                element is StringConstantExpressionAst { StringConstantType: StringConstantType.BareWord, Value: "--%" }))
        {
            return null;
        }

        var draftFunction = includeDraft && command.InvocationOperator == TokenKind.Unknown &&
            name.StringConstantType == StringConstantType.BareWord && name.Extent.Text == name.Value &&
            IsSimpleName(name.Value.AsSpan(), allowDots: false)
                ? FindDraftFunction(script, command, name.Value, tokens, errors)
                : null;
        return new CommandSignatureContext(name.Value, command, caret, pendingArrayEnd, draftFunction);
    }

    internal static FunctionDefinitionAst? FindDraftFunction(
        ScriptBlockAst script, CommandAst command, string name, Token[] tokens, ParseError[] errors)
    {
        var scopeNodes = EditorDraftScope.FindScopeNodes(script);
        if (EditorDraftScope.Find(script, command, scopeNodes, tokens, errors) is not { } scope)
        {
            return null;
        }

        var matches = scopeNodes.OfType<FunctionDefinitionAst>().Where(function =>
            string.Equals(UnqualifiedName(function), name, StringComparison.OrdinalIgnoreCase) &&
            scope.MayPrecede(function)).Take(2).ToArray();
        return matches is [FunctionDefinitionAst definition] &&
            scope.IsVerifiedDeclaration(definition, GetFunctionNameToken(definition, tokens)) &&
            (!NeedsContextGuard(definition) || !EditorDraftScope.HasUncertainParameters(command))
            ? definition : null;
    }

    private static bool NeedsContextGuard(FunctionDefinitionAst? definition) =>
        definition?.Parent is NamedBlockAst { Unnamed: false } or { Parent: ScriptBlockAst { Parent: FunctionDefinitionAst } };

    internal static string UnqualifiedName(FunctionDefinitionAst definition) =>
        definition.Name[(definition.Name.LastIndexOf(':') + 1)..];

    internal static bool IsRootDeclaration(ScriptBlockAst script, FunctionDefinitionAst definition,
        Token? nameToken, Token[] tokens, ParseError[] errors, int commandStart) =>
        IsDeclarationIn(script.EndBlock, definition, nameToken, tokens, errors, commandStart);

    internal static bool IsDeclarationIn(NamedBlockAst? block, FunctionDefinitionAst definition,
        Token? nameToken, Token[] tokens, ParseError[] errors, int commandStart, bool allowFilter = false)
    {
        if (definition.IsFilter && !allowFilter || definition.IsWorkflow ||
            !ReferenceEquals(definition.Parent, block) ||
            !IsSimpleName(definition.Name.AsSpan(), allowDots: false) ||
            definition.Extent.EndOffset > commandStart ||
            errors.Any(error => error.Extent.StartOffset < definition.Extent.EndOffset &&
                error.Extent.EndOffset >= definition.Extent.StartOffset))
        {
            return false;
        }

        // The name on the AST is decoded; require the literal bare spelling in source.
        return string.Equals(nameToken?.Text, definition.Name, StringComparison.OrdinalIgnoreCase) &&
            tokens.Any(token => token.Kind == TokenKind.RCurly && token.Extent.EndOffset == definition.Extent.EndOffset);
    }

    internal static Token? GetFunctionNameToken(FunctionDefinitionAst definition, IReadOnlyList<Token> tokens)
    {
        var offset = definition.Extent.StartOffset;
        for (var i = 0; i + 1 < tokens.Count && tokens[i].Extent.StartOffset <= offset; i++)
        {
            if (tokens[i] is StringExpandableToken { NestedTokens: { } nested } stringToken &&
                offset < stringToken.Extent.EndOffset && GetFunctionNameToken(definition, nested) is { } name)
            {
                return name;
            }

            if (tokens[i].Extent.StartOffset == offset &&
                tokens[i].Kind is TokenKind.Function or TokenKind.Filter or TokenKind.Workflow)
            {
                for (var j = i + 1; j < tokens.Count && tokens[j].Extent.StartOffset < definition.Body.Extent.StartOffset; j++)
                {
                    if (tokens[j].Kind is not (TokenKind.Comment or TokenKind.NewLine or TokenKind.LineContinuation))
                    {
                        return tokens[j];
                    }
                }
                return null;
            }
        }

        return null;
    }

    public static bool IsCommandName(string name)
    {
        var separator = name.IndexOf('\\');
        if (separator < 0)
        {
            return IsSimpleName(name.AsSpan(), allowDots: false);
        }

        return IsSimpleName(name.AsSpan(0, separator), allowDots: true) &&
            IsSimpleName(name.AsSpan(separator + 1), allowDots: false);
    }

    internal static bool IsBareName(ReadOnlySpan<char> name) =>
        IsSimpleName(name, allowDots: false) && name[0] is not ('?' or '%');

    private static bool IsSimpleName(ReadOnlySpan<char> name, bool allowDots)
    {
        if (!allowDots && (name.SequenceEqual("?") || name.SequenceEqual("%")))
        {
            return true;
        }

        if (name.IsEmpty || !(char.IsLetterOrDigit(name[0]) || name[0] == '_'))
        {
            return false;
        }

        foreach (var ch in name)
        {
            if (!(char.IsLetterOrDigit(ch) || ch is '_' or '-' || allowDots && ch == '.'))
            {
                return false;
            }
        }

        return true;
    }

    private static bool ContainsCaret(Ast node, string source, int caret, int? pendingArrayEnd)
    {
        var extent = node.Extent;
        if (node is not CommandAst command)
        {
            return extent.StartOffset < caret && caret < extent.EndOffset;
        }

        return command.CommandElements[0].Extent.StartOffset <= caret &&
            (caret <= extent.EndOffset || pendingArrayEnd == extent.EndOffset ||
             IsArgumentGap(source.AsSpan(extent.EndOffset, caret - extent.EndOffset)));
    }

    private static bool IsArgumentGap(ReadOnlySpan<char> gap)
    {
        for (var i = 0; i < gap.Length; i++)
        {
            var ch = gap[i];
            if (char.IsWhiteSpace(ch) && ch is not ('\n' or '\r'))
            {
                continue;
            }

            if (ch == '`' && i + 1 < gap.Length && gap[i + 1] is '\r' or '\n')
            {
                i++;
                if (gap[i] == '\r' && i + 1 < gap.Length && gap[i + 1] == '\n')
                {
                    i++;
                }

                continue;
            }

            return false;
        }

        return true;
    }
}
