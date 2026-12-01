using System.Management.Automation.Language;

namespace PowerShellAnalyzer.PowerShell;

internal sealed class EditorDraftScope(ScriptBlockAst scope, NamedBlockAst block, int commandStart,
    bool precedingDotInvocation, Token[] tokens, ParseError[] errors)
{
    public static IEnumerable<Ast> FindScopeNodes(ScriptBlockAst script) =>
        script.FindAll(static ast => ast is FunctionDefinitionAst or CommandAst { InvocationOperator: TokenKind.Dot },
            searchNestedScriptBlocks: true);

    public static EditorDraftScope? Find(ScriptBlockAst script, CommandAst command, IEnumerable<Ast> scopeNodes,
        Token[] tokens, ParseError[] errors)
    {
        if (FindInvocationScope(script, command, tokens, errors) is not { EndBlock: { } block } scope)
        {
            return null;
        }

        var commandStart = command.Extent.StartOffset;
        var precedingDotInvocation = scopeNodes.OfType<CommandAst>().Any(dot =>
            dot.Extent.StartOffset < commandStart && MayShareScope(dot, scope));
        if (precedingDotInvocation && !ReferenceEquals(scope, script))
        {
            // Dot invocation can replace declarations in this scope. Don't resolve or interpret it.
            return null;
        }

        var declarationStarts = scopeNodes.OfType<FunctionDefinitionAst>()
            .Select(definition => definition.Extent.StartOffset).ToHashSet();
        if (tokens.Any(token => token.Extent.StartOffset < commandStart &&
            token.Kind is TokenKind.Function or TokenKind.Filter or TokenKind.Workflow &&
            !declarationStarts.Contains(token.Extent.StartOffset)))
        {
            // A declaration recovered as an ErrorStatementAst can still make an earlier one ambiguous.
            return null;
        }

        return new(scope, block, commandStart, precedingDotInvocation, tokens, errors);
    }

    public bool MayPrecede(FunctionDefinitionAst definition)
    {
        if (definition.Extent.StartOffset >= commandStart)
        {
            return false;
        }

        // A root dot invocation can run another body in this scope. Outward
        // qualifiers can also escape a function boundary.
        var separator = definition.Name.LastIndexOf(':');
        return precedingDotInvocation || MayShareScope(definition, scope) ||
            (separator >= 0 && !definition.Name.AsSpan(0, separator).Equals("local", StringComparison.OrdinalIgnoreCase) &&
                !definition.Name.AsSpan(0, separator).Equals("private", StringComparison.OrdinalIgnoreCase));
    }

    public bool HasPrecedingDotInvocation => precedingDotInvocation;

    public bool MayRunBeforeCall(Ast node) => node.Extent.StartOffset < commandStart && MayShareScope(node, scope);

    public bool IsVerifiedDeclaration(FunctionDefinitionAst definition, Token? nameToken, bool allowFilter = false) =>
        CommandSignatureContext.IsDeclarationIn(block, definition, nameToken, tokens, errors, commandStart, allowFilter);

    public static bool HasUncertainParameters(CommandAst command) => command.CommandElements.Skip(1).Any(element =>
        element is VariableExpressionAst { Splatted: true } or CommandParameterAst { ParameterName: "-" or "--" } or
            StringConstantExpressionAst { StringConstantType: StringConstantType.BareWord, Value: "--" or "--%" });

    internal static ScriptBlockAst? FindInvocationScope(ScriptBlockAst script, CommandAst command,
        Token[] tokens, ParseError[] errors)
    {
        Ast child = command;
        for (var parent = command.Parent; parent is not null; child = parent, parent = parent.Parent)
        {
            if (parent is FunctionDefinitionAst or TrapStatementAst)
            {
                // Inline defaults aren't body statements; traps can run before earlier declarations.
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
        // Search only the call's own scope. Its runtime parent is the caller,
        // not necessarily the textual enclosing function.
        for (var body = scope; !ReferenceEquals(body, script);)
        {
            if (body.Parent is not FunctionDefinitionAst
                {
                    IsFilter: false, IsWorkflow: false,
                    Parent: NamedBlockAst { Unnamed: true, Parent: ScriptBlockAst enclosing } block
                } owner ||
                !ReferenceEquals(owner.Body, body) || !ReferenceEquals(enclosing.EndBlock, block) ||
                !CommandSignatureContext.IsBareName(owner.Name.AsSpan()) ||
                CommandSignatureContext.GetFunctionNameToken(owner, tokens)?.Text != owner.Name ||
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

    private static bool MayShareScope(Ast node, ScriptBlockAst scope)
    {
        // Arbitrary script blocks can be evaluated in the current scope.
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
}
