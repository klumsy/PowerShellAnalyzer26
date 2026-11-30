using System.Text.RegularExpressions;
using System.Management.Automation.Language;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.PowerShell;

internal static class EditorDraftCompletion
{
    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;
    private static readonly Regex DeclarationKeyword = new(
        @"(?:^|[^\p{L}\p{Nd}_-])(?:function|filter|workflow)(?:$|[^\p{L}\p{Nd}_-])",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    internal static bool MayContainDeclaration(string source) => DeclarationKeyword.IsMatch(source);

    public static CompletionItem[] Complete(string source, int caret, Func<string, int, CompletionItem[]> complete,
        Func<string, bool> hasLiveCommand, CancellationToken cancellationToken)
    {
        // Avoid a second parse on native-only inputs (including DSC and using completion).
        if (!MayContainDeclaration(source))
        {
            return LineCommentHelpCompletion.Complete(source, caret, complete) ?? complete(source, caret);
        }

        // The native parser can perform discovery, too. Don't hand it a guarded draft.
        if (CommandSignatureContext.ParseWithoutDiscovery(source, out var tokens, out var errors) is not { } script)
        {
            return [];
        }

        var definitions = script.FindAll(static ast => ast is FunctionDefinitionAst, searchNestedScriptBlocks: true)
            .Cast<FunctionDefinitionAst>()
            .Select(definition => (Ast: definition, NameToken: CommandSignatureContext.GetFunctionNameToken(definition, tokens)))
            .Where(static definition => definition.NameToken is not null)
            .ToArray();
        if (LineCommentHelpCompletion.Complete(source, caret, complete) is { } help)
        {
            return help;
        }
        if (definitions.Length == 0)
        {
            return complete(source, caret);
        }

        var context = CommandSignatureContext.FindCommand(source, caret, includeDraft: false, script, tokens, errors);
        if (tokens.FirstOrDefault(token => token.Extent.StartOffset < caret && caret <= token.Extent.EndOffset) is { } active &&
            IsBareName(active.Text))
        {
            var typed = source[active.Extent.StartOffset..caret];
            if (!definitions.Any(definition =>
            {
                var name = CommandSignatureContext.UnqualifiedName(definition.Ast);
                return name.StartsWith(typed, StringComparison.OrdinalIgnoreCase) || Names.Equals(name, context?.InvocationName);
            }))
            {
                // An unrelated bare token cannot complete to a draft name. Keep the
                // original AST context so SDK inference (such as OutputType) still works.
                return complete(source, caret);
            }
        }

        // The SDK discovers functions throughout the buffer and can bind to them before
        // consulting live commands. Hide only declaration names, keeping all offsets,
        // line breaks, scopes, and other input to the native completer intact.
        const char firstMarker = '\uE000';
        const char lastMarker = '\uF8FF';
        var marker = firstMarker;
        while (source.Contains(marker) && marker < lastMarker)
        {
            marker++;
        }
        if (source.Contains(marker))
        {
            return [];
        }

        var nativeSource = source.ToCharArray();
        foreach (var (_, nameToken) in definitions)
        {
            var extent = nameToken!.Extent;
            for (var i = extent.StartOffset; i < extent.EndOffset; i++)
            {
                if (source[i] is not ('\r' or '\n') &&
                    !(source[i] == '`' && i + 1 < extent.EndOffset && source[i + 1] is '\r' or '\n'))
                {
                    nativeSource[i] = marker;
                }
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        var sdk = complete(new string(nativeSource), caret)
            .Where(item => item.Kind != CompletionKind.Command || !item.CompletionText.Contains(marker))
            .ToArray();
        cancellationToken.ThrowIfCancellationRequested();

        if (context is null ||
            !CommandSignatureContext.IsRootInvocation(script, context.Command) ||
            context.Command is not { InvocationOperator: TokenKind.Unknown } command ||
            command.CommandElements[0] is not StringConstantExpressionAst { StringConstantType: StringConstantType.BareWord } name ||
            name.Extent.Text != name.Value || !IsBareName(name.Value))
        {
            return sdk;
        }

        var completingCommand = caret <= name.Extent.EndOffset;
        var extentToReplace = completingCommand ? name.Extent : FindParameterToken(command, caret);
        if (extentToReplace is null || caret <= extentToReplace.StartOffset ||
            !tokens.Any(token => token.Extent.StartOffset == extentToReplace.StartOffset &&
                token.Extent.EndOffset == extentToReplace.EndOffset) ||
            sdk.Any(item => item.ReplacementIndex != extentToReplace.StartOffset ||
                item.ReplacementLength != extentToReplace.EndOffset - extentToReplace.StartOffset))
        {
            return sdk;
        }

        var prefix = source[extentToReplace.StartOffset..caret];
        var commandStart = name.Extent.StartOffset;
        var declarationStarts = definitions.Select(definition => definition.Ast.Extent.StartOffset).ToHashSet();
        if (tokens.Any(token => token.Extent.StartOffset < commandStart &&
            token.Kind is TokenKind.Function or TokenKind.Filter or TokenKind.Workflow &&
            !declarationStarts.Contains(token.Extent.StartOffset)))
        {
            // A recovered declaration may exist only as an ErrorStatementAst.
            // It can still make an earlier definition ambiguous.
            return sdk;
        }

        var draft = new List<CompletionItem>();
        var seen = sdk.Select(static item => item.CompletionText).ToHashSet(Names);
        foreach (var group in definitions.Where(definition => definition.Ast.Extent.StartOffset < commandStart)
            .GroupBy(definition => CommandSignatureContext.UnqualifiedName(definition.Ast), Names))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!(completingCommand ? group.Key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) : Names.Equals(group.Key, name.Value)) ||
                group.Take(2).ToArray() is not [var definition] ||
                !CommandSignatureContext.IsRootDeclaration(script, definition.Ast, definition.NameToken, tokens, errors, commandStart) ||
                hasLiveCommand(definition.Ast.Name))
            {
                continue;
            }

            if (completingCommand)
            {
                Add(definition.Ast.Name, definition.Ast.Name, $"Draft function in this document: {definition.Ast.Name}", CompletionKind.Command);
            }
            else if (DraftFunctionSignature.Read(definition.Ast, cancellationToken) is { } declaration)
            {
                var used = BoundParameters(command, extentToReplace, declaration);
                foreach (var parameter in declaration.Aliases.Keys)
                {
                    if (!used.Contains(parameter) && IsBareName(parameter) &&
                        parameter.AsSpan().StartsWith(prefix.AsSpan(1), StringComparison.OrdinalIgnoreCase))
                    {
                        Add("-" + parameter, parameter, $"Declared parameter of draft function {definition.Ast.Name}", CompletionKind.ParameterName);
                    }
                }
            }
        }

        return draft.Count == 0 ? sdk : [.. sdk, .. draft];

        void Add(string text, string label, string details, CompletionKind kind)
        {
            if (seen.Add(text))
            {
                draft.Add(new(text, label, details, extentToReplace.StartOffset,
                    extentToReplace.EndOffset - extentToReplace.StartOffset, kind));
            }
        }
    }

    private static IScriptExtent? FindParameterToken(CommandAst command, int caret)
    {
        IScriptExtent? target = null;
        foreach (var element in command.CommandElements.Skip(1))
        {
            if (element is VariableExpressionAst { Splatted: true } ||
                element is CommandParameterAst { ParameterName: "-" or "--" } ||
                element is StringConstantExpressionAst { StringConstantType: StringConstantType.BareWord, Value: "--" or "--%" })
            {
                return null;
            }

            if (element.Extent.StartOffset < caret && caret <= element.Extent.EndOffset &&
                (element is CommandParameterAst { Argument: null } parameter &&
                    parameter.Extent.Text == "-" + parameter.ParameterName && IsBareName(parameter.ParameterName) ||
                 element is StringConstantExpressionAst { StringConstantType: StringConstantType.BareWord, Value: "-" } &&
                    element.Extent.Text == "-"))
            {
                target = element.Extent;
            }
        }

        return target;
    }

    private static HashSet<string> BoundParameters(CommandAst command, IScriptExtent target, DraftFunctionSignature declaration)
    {
        var used = new HashSet<string>(Names);
        foreach (var argument in command.CommandElements.OfType<CommandParameterAst>()
            .Where(argument => argument.Extent.StartOffset != target.StartOffset))
        {
            var spelling = argument.ParameterName;
            var exact = declaration.Aliases.FirstOrDefault(pair =>
                Names.Equals(pair.Key, spelling) || pair.Value.Contains(spelling, Names));
            if (exact.Key is { } key)
            {
                used.Add(key);
            }
            else
            {
                used.UnionWith(declaration.Aliases.Keys.Where(key => key.StartsWith(spelling, StringComparison.OrdinalIgnoreCase)));
            }
        }
        return used;
    }

    private static bool IsBareName(string name) => name.Length > 0 &&
        (char.IsLetterOrDigit(name[0]) || name[0] == '_') &&
        name.All(static ch => char.IsLetterOrDigit(ch) || ch is '_' or '-');
}
