using System.Management.Automation.Language;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.PowerShell;

internal static class EditorDraftCompletion
{
    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;
    public static CompletionItem[] Complete(string source, int caret, Func<string, int, CompletionItem[]> complete,
        Func<string, bool> hasLiveCommand, CancellationToken cancellationToken)
    {
        switch (EditorCompletionGuard.Classify(source))
        {
            case EditorCompletionGuard.Route.Native:
                return LineCommentHelpCompletion.Complete(source, caret, complete) ?? complete(source, caret);
            case EditorCompletionGuard.Route.NativeWithoutExtraParsing:
                return complete(source, caret);
            case EditorCompletionGuard.Route.Decline:
                return [];
        }

        if (CommandSignatureContext.ParseWithIsolatedDynamicKeywords(source, out var tokens, out var errors) is not { } script)
        {
            return [];
        }

        // Both original and projected SDK input can be parsed again. Keep all of
        // this guarded path isolated, without changing the SDK's native-only path.
        return CommandSignatureContext.WithIsolatedDynamicKeywords(() =>
            CompleteGuarded(source, caret, complete, hasLiveCommand, cancellationToken, script, tokens, errors));
    }

    private static CompletionItem[] CompleteGuarded(string source, int caret, Func<string, int, CompletionItem[]> complete,
        Func<string, bool> hasLiveCommand, CancellationToken cancellationToken, ScriptBlockAst script, Token[] tokens, ParseError[] errors)
    {
        if (LineCommentHelpCompletion.Complete(source, caret, complete) is { } help)
        {
            return help;
        }

        if (FindSlot(source, caret, script, tokens) is not { } slot)
        {
            return complete(source, caret);
        }

        var scopeNodes = script.FindAll(static ast => ast is FunctionDefinitionAst or CommandAst { InvocationOperator: TokenKind.Dot },
            searchNestedScriptBlocks: true);
        var allDefinitions = scopeNodes.OfType<FunctionDefinitionAst>().ToArray();
        if (slot.Kind == SlotKind.CommandArgument)
        {
            // Let argument completers see the original source and run exactly once.
            // The SDK also falls back to plain name-only rows from its draft index.
            var native = complete(source, caret);
            var names = allDefinitions.Select(CommandSignatureContext.UnqualifiedName).Where(slot.Matches).ToHashSet(Names);
            return names.Count == 0 ? native : native.Where(item => item.Kind != CompletionKind.Command ||
                !names.Contains(item.ListItemText) || !Names.Equals(item.ListItemText, item.ToolTip) ||
                !Names.Equals(item.ListItemText, item.CompletionText.Trim('\'', '"')) || hasLiveCommand(item.ListItemText)).ToArray();
        }

        var definitions = allDefinitions
            .Where(definition => slot.Matches(CommandSignatureContext.UnqualifiedName(definition)))
            .Select(definition => (Ast: definition, NameToken: CommandSignatureContext.GetFunctionNameToken(definition, tokens)))
            .ToArray();
        if (definitions.All(static definition => definition.NameToken is null))
        {
            return complete(source, caret);
        }

        // The SDK discovers functions throughout the buffer and can bind to them before
        // consulting live commands. Hide only names relevant to this slot, keeping the
        // source layout and unrelated declarations available for native inference.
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
            if (nameToken is null)
            {
                continue;
            }
            var extent = nameToken.Extent;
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

        var (command, extentToReplace, _, kind) = slot;
        if (command.InvocationOperator != TokenKind.Unknown ||
            command.CommandElements[0] is not StringConstantExpressionAst { StringConstantType: StringConstantType.BareWord } name ||
            name.Extent.Text != name.Value || !IsBareName(name.Value) ||
            kind == SlotKind.ParameterName && HasUncertainParameters(command) ||
            !HasCompatibleSpan(slot, sdk) ||
            FindDraftScope(script, command, tokens, errors) is not { EndBlock: { } block } scope)
        {
            return sdk;
        }

        var completingCommand = kind == SlotKind.CommandName;
        var commandStart = name.Extent.StartOffset;
        var precedingDotInvocation = scopeNodes.OfType<CommandAst>().Any(dot =>
            dot.Extent.StartOffset < commandStart && MayShareScope(dot, scope));
        if (precedingDotInvocation && !ReferenceEquals(scope, script))
        {
            // A dot invocation can install or replace declarations in this scope.
            // Do not try to resolve its target or predict what it would run.
            return sdk;
        }

        var declarationStarts = allDefinitions.Select(definition => definition.Extent.StartOffset).ToHashSet();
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
        // Preserve root ambiguity when dot invocation can run another body in this scope.
        foreach (var group in definitions.Where(definition => definition.Ast.Extent.StartOffset < commandStart &&
                (precedingDotInvocation || MayDeclareInScope(definition.Ast, scope)))
            .GroupBy(definition => CommandSignatureContext.UnqualifiedName(definition.Ast), Names))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (group.Take(2).ToArray() is not [var definition] ||
                !CommandSignatureContext.IsDeclarationIn(block, definition.Ast, definition.NameToken, tokens, errors, commandStart) ||
                completingCommand && seen.Contains(definition.Ast.Name) ||
                hasLiveCommand(definition.Ast.Name))
            {
                continue;
            }

            if (completingCommand)
            {
                Add(definition.Ast.Name, definition.Ast.Name, $"Draft function in this document: {definition.Ast.Name}", CompletionKind.Command);
            }
            else
            {
                foreach (var parameter in MatchDeclaredParameters(definition.Ast, slot, cancellationToken))
                {
                    Add("-" + parameter, parameter, $"Declared parameter of draft function {definition.Ast.Name}", CompletionKind.ParameterName);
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

    private static ScriptBlockAst? FindDraftScope(ScriptBlockAst script, CommandAst command, Token[] tokens, ParseError[] errors)
    {
        Ast child = command;
        for (var parent = command.Parent; parent is not null; child = parent, parent = parent.Parent)
        {
            if (parent is FunctionDefinitionAst or TrapStatementAst)
            {
                // Inline defaults are not body statements; traps can run before earlier declarations.
                return null;
            }
            if (parent is ScriptBlockAst scope)
            {
                return scope.EndBlock is { Unnamed: true } block && ReferenceEquals(child, block) &&
                    IsPlainFunctionChain(script, scope, tokens, errors) ? scope : null;
            }
        }
        return null;
    }

    private static bool IsPlainFunctionChain(ScriptBlockAst script, ScriptBlockAst scope, Token[] tokens, ParseError[] errors)
    {
        // Only the invocation's own scope is searched. A function's runtime
        // parent is its caller, not necessarily the textual enclosing function.
        for (var body = scope; !ReferenceEquals(body, script);)
        {
            if (body.Parent is not FunctionDefinitionAst
                {
                    IsFilter: false, IsWorkflow: false,
                    Parent: NamedBlockAst { Unnamed: true, Parent: ScriptBlockAst enclosing } block
                } owner ||
                !ReferenceEquals(owner.Body, body) || !ReferenceEquals(enclosing.EndBlock, block) ||
                !IsBareName(owner.Name) || CommandSignatureContext.GetFunctionNameToken(owner, tokens)?.Text != owner.Name ||
                !tokens.Any(token => token.Kind == TokenKind.RCurly && token.Extent.EndOffset == body.Extent.EndOffset) ||
                errors.Any(error => error.Extent.StartOffset <= body.Extent.StartOffset &&
                    error.Extent.EndOffset >= owner.Extent.StartOffset))
            {
                return false;
            }
            body = enclosing;
        }
        return true;
    }

    private static bool MayDeclareInScope(FunctionDefinitionAst definition, ScriptBlockAst scope)
    {
        // Explicit outward scopes can escape a function boundary.
        var separator = definition.Name.LastIndexOf(':');
        return separator >= 0 && !definition.Name.AsSpan(0, separator).Equals("local", StringComparison.OrdinalIgnoreCase) &&
            !definition.Name.AsSpan(0, separator).Equals("private", StringComparison.OrdinalIgnoreCase) ||
            MayShareScope(definition, scope);
    }

    private static bool MayShareScope(Ast node, ScriptBlockAst scope)
    {
        // Arbitrary script blocks (unlike ordinary function bodies) do not
        // prove a separate scope: they can be evaluated in the current scope.
        for (var parent = node.Parent; parent is not null; parent = parent.Parent)
        {
            if (ReferenceEquals(parent, scope))
            {
                return true;
            }
            if (parent is ScriptBlockAst { Parent: FunctionDefinitionAst owner } body && ReferenceEquals(owner.Body, body))
            {
                return false;
            }
        }
        return false;
    }

    internal static bool HasCompatibleSpan(CompletionSlot slot, IReadOnlyList<CompletionItem> items) =>
        items.All(item => item.ReplacementIndex == slot.Extent.StartOffset &&
            item.ReplacementLength == slot.Extent.EndOffset - slot.Extent.StartOffset);

    internal static IEnumerable<string> MatchDeclaredParameters(FunctionDefinitionAst definition, CompletionSlot slot,
        CancellationToken cancellationToken)
    {
        if (DraftFunctionSignature.Read(definition, cancellationToken) is not { } declaration)
        {
            yield break;
        }

        var used = BoundParameters(slot.Command, slot.Extent, declaration);
        foreach (var parameter in declaration.Aliases.Keys)
        {
            if (!used.Contains(parameter) && IsBareName(parameter) &&
                parameter.AsSpan().StartsWith(slot.Prefix.AsSpan(1), StringComparison.OrdinalIgnoreCase))
            {
                yield return parameter;
            }
        }
    }

    internal static CompletionSlot? FindSlot(string source, int caret, ScriptBlockAst script, Token[] tokens)
    {
        // No token means no draft name slot: preserve native member inference and
        // implicit argument completion, even when they depend on a draft declaration.
        if (caret > source.Length ||
            tokens.FirstOrDefault(token => token.Extent.StartOffset < caret && caret <= token.Extent.EndOffset) is not { } active ||
            active.Kind is not (TokenKind.Generic or TokenKind.Identifier or TokenKind.Parameter or
                TokenKind.StringLiteral or TokenKind.StringExpandable))
        {
            return null;
        }

        var start = active.Extent.StartOffset;
        var prefix = source[start..caret];
        var element = script.Find(node => node.Extent.StartOffset == start &&
            node.Extent.EndOffset == active.Extent.EndOffset &&
            (node is CommandParameterAst { Argument: null } or StringConstantExpressionAst) &&
            (node.Parent is CommandAst || node.Parent is CommandParameterAst { Parent: CommandAst }),
            searchNestedScriptBlocks: true);

        if (element is CommandParameterAst parameter && parameter.Parent is CommandAst parameterCommand &&
            active.Text == "-" + parameter.ParameterName && IsBareName(parameter.ParameterName))
        {
            return new(parameterCommand, active.Extent, prefix, SlotKind.ParameterName);
        }

        if (element is not StringConstantExpressionAst literal ||
            (literal.Parent as CommandAst ?? literal.Parent?.Parent as CommandAst) is not { } command)
        {
            return null;
        }

        var isCommandName = ReferenceEquals(command.CommandElements[0], literal);
        if (!isCommandName && literal.Parent is CommandAst && active.Text == "-")
        {
            return new(command, active.Extent, prefix, SlotKind.ParameterName);
        }

        // On a literal argument PowerShell can fall back to command-name matches.
        // Isolate only matching draft declarations, and never add draft rows here.
        if (literal.StringConstantType is StringConstantType.SingleQuoted or StringConstantType.DoubleQuoted)
        {
            prefix = prefix.TrimStart('\'', '"').TrimEnd('\'', '"');
        }

        return IsBareName(literal.Value) && IsBareName(prefix)
            ? new(command, active.Extent, prefix, isCommandName ? SlotKind.CommandName : SlotKind.CommandArgument)
            : null;
    }

    internal static bool HasUncertainParameters(CommandAst command) => command.CommandElements.Skip(1).Any(element =>
        element is VariableExpressionAst { Splatted: true } or CommandParameterAst { ParameterName: "-" or "--" } or
            StringConstantExpressionAst { StringConstantType: StringConstantType.BareWord, Value: "--" or "--%" });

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

    internal enum SlotKind { CommandName, ParameterName, CommandArgument }

    internal sealed record CompletionSlot(CommandAst Command, IScriptExtent Extent, string Prefix, SlotKind Kind)
    {
        public bool Matches(string name) => Kind == SlotKind.ParameterName
            ? Names.Equals(name, Command.GetCommandName())
            : name.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase);
    }
}
