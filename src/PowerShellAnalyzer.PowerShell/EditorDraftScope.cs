using System.Management.Automation.Language;

namespace PowerShellAnalyzer.PowerShell;

internal sealed class EditorDraftScope(ScriptBlockAst scope, NamedBlockAst block, int commandStart,
    Token[] tokens, ParseError[] errors)
{
    public static IEnumerable<Ast> FindScopeNodes(ScriptBlockAst script) =>
        script.FindAll(static ast => ast is FunctionDefinitionAst or CommandAst { InvocationOperator: TokenKind.Dot },
            searchNestedScriptBlocks: true);

    public static EditorDraftScope? Find(ScriptBlockAst script, CommandAst command, IEnumerable<Ast> scopeNodes,
        Token[] tokens, ParseError[] errors)
    {
        if (FindInvocationBody(script, command, tokens, errors, allowNamedBlocks: true) is not { } body)
        {
            return null;
        }

        var commandStart = command.Extent.StartOffset;
        var draftScope = new EditorDraftScope(body.Scope, body.Block, commandStart, tokens, errors);
        draftScope.HasPrecedingDotInvocation = scopeNodes.OfType<CommandAst>().Any(draftScope.MayRunBeforeCall);
        if (draftScope.HasPrecedingDotInvocation && (!ReferenceEquals(body.Scope, script) || !body.Block.Unnamed) ||
            !body.Block.Unnamed && body.Scope.Find(node => draftScope.MayRunBeforeCall(node) && ChangesCommandBindings(node),
                searchNestedScriptBlocks: true) is not null)
        {
            // Do not infer a named block's bindings through dynamic writes or dot invocation.
            return null;
        }

        var declarationStarts = scopeNodes.OfType<FunctionDefinitionAst>()
            .Select(definition => definition.Extent.StartOffset).ToHashSet();
        if (tokens.Any(token => (!body.Block.Unnamed || token.Extent.StartOffset < commandStart) &&
            token.Kind is TokenKind.Function or TokenKind.Filter or TokenKind.Workflow &&
            !declarationStarts.Contains(token.Extent.StartOffset)))
        {
            // A declaration recovered as an ErrorStatementAst can still make an earlier one ambiguous.
            return null;
        }

        return draftScope;
    }

    public bool MayPrecede(FunctionDefinitionAst definition)
    {
        if (block.Unnamed && definition.Extent.StartOffset >= commandStart)
        {
            return false;
        }

        // A root dot invocation can run another body in this scope. Outward
        // qualifiers can also escape a function boundary.
        var separator = definition.Name.LastIndexOf(':');
        return HasPrecedingDotInvocation || MayRunBeforeCall(definition) ||
            (separator >= 0 && !definition.Name.AsSpan(0, separator).Equals("local", StringComparison.OrdinalIgnoreCase) &&
                !definition.Name.AsSpan(0, separator).Equals("private", StringComparison.OrdinalIgnoreCase));
    }

    public bool HasPrecedingDotInvocation { get; private set; }

    public bool MayRunBeforeCall(Ast node)
    {
        var origin = DirectChildInScope(node, scope);
        if (block.Unnamed)
        {
            return origin is not null && node.Extent.StartOffset < commandStart;
        }

        // process can run more than once. A later write may have run for an earlier item.
        return origin is NamedBlockAst phase
            ? ReferenceEquals(phase, block)
                ? PhaseOf(phase) == Phase.Process || node.Extent.StartOffset < commandStart
                : (int)PhaseOf(phase) < (int)PhaseOf(block)
            : origin is not null;
    }

    public bool IsVerifiedDeclaration(FunctionDefinitionAst definition, Token? nameToken, bool allowFilter = false)
    {
        if (ReferenceEquals(definition.Parent, block))
        {
            return CommandSignatureContext.IsDeclarationIn(block, definition, nameToken, tokens, errors, commandStart, allowFilter);
        }

        // process may receive no items and clean can run after an early termination.
        // Only begin can supply a declaration to a later phase on every normal invocation.
        return PhaseOf(block) is Phase.Process or Phase.End && scope.BeginBlock is { Traps: null or { Count: 0 } } begin &&
            ReferenceEquals(definition.Parent, begin) &&
            CommandSignatureContext.IsDeclarationIn(begin, definition, nameToken, tokens, errors, begin.Extent.EndOffset, allowFilter) &&
            !errors.Any(error => error.Extent.EndOffset >= begin.Extent.StartOffset && error.Extent.StartOffset < definition.Extent.StartOffset) &&
            begin.Find(node => node.Extent.StartOffset < definition.Extent.StartOffset &&
                node is ReturnStatementAst or ThrowStatementAst or BreakStatementAst or ContinueStatementAst or ExitStatementAst &&
                ReferenceEquals(DirectChildInScope(node, scope), begin), searchNestedScriptBlocks: true) is null;
    }

    public static bool HasUncertainParameters(CommandAst command) => command.CommandElements.Skip(1).Any(element =>
        element is VariableExpressionAst { Splatted: true } or CommandParameterAst { ParameterName: "-" or "--" } or
            StringConstantExpressionAst { StringConstantType: StringConstantType.BareWord, Value: "--" or "--%" });

    internal static ScriptBlockAst? FindInvocationScope(ScriptBlockAst script, CommandAst command,
        Token[] tokens, ParseError[] errors) => FindInvocationBody(script, command, tokens, errors, allowNamedBlocks: false)?.Scope;

    internal static StatementAst? FindStraightLineCommandStatement(PipelineAst pipeline, NamedBlockAst block)
    {
        if (ReferenceEquals(pipeline.Parent, block)) return pipeline;
        if (pipeline.Background || pipeline.PipelineElements.Any(element => element.Redirections.Count != 0) ||
            pipeline.Find(static node => ChangesCommandBindings(node) || node is ScriptBlockExpressionAst or
                CommandAst { InvocationOperator: TokenKind.Dot or TokenKind.Ampersand }, searchNestedScriptBlocks: false) is not null)
            return null;

        // Only transparent wrappers with one executable statement. A sibling statement,
        // expandable string, control-flow condition, or callback can introduce another binding.
        Ast current = pipeline;
        for (var depth = 0; depth < 16; depth++)
        {
            if (ReferenceEquals(current.Parent, block)) return current as StatementAst;
            switch (current.Parent)
            {
                case ParenExpressionAst paren when ReferenceEquals(paren.Pipeline, current):
                case StatementBlockAst { Traps: null or { Count: 0 }, Statements: [var only],
                    Parent: ArrayExpressionAst or SubExpressionAst } when ReferenceEquals(only, current):
                case ArrayExpressionAst or SubExpressionAst when current is StatementBlockAst:
                case CommandExpressionAst { Redirections.Count: 0 } wrapper when ReferenceEquals(wrapper.Expression, current):
                case PipelineAst { Background: false, PipelineElements: [var sole] } when ReferenceEquals(sole, current):
                case AssignmentStatementAst { Operator: TokenKind.Equals,
                    Left: VariableExpressionAst { Splatted: false, VariablePath.IsUnqualified: true } } assignment
                    when ReferenceEquals(assignment.Right, current) && ReferenceEquals(assignment.Parent, block):
                case ReturnStatementAst statement when ReferenceEquals(statement.Pipeline, current) &&
                    ReferenceEquals(statement.Parent, block):
                    current = current.Parent;
                    break;
                default:
                    return null;
            }
        }
        return null;
    }

    internal static (ScriptBlockAst Scope, NamedBlockAst Block)? FindInvocationBody(ScriptBlockAst script, CommandAst command,
        Token[] tokens, ParseError[] errors, bool allowNamedBlocks)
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
                return child is NamedBlockAst block && IsBodyBlock(scope, block, allowNamedBlocks) &&
                    IsDirectFunctionChain(script, scope, tokens, errors, allowNamedBlocks) ? (scope, block) : null;
            }
        }
        return null;
    }

    private static bool IsDirectFunctionChain(ScriptBlockAst script, ScriptBlockAst scope, Token[] tokens, ParseError[] errors,
        bool allowNamedBlocks)
    {
        // Search only the call's own scope. Its runtime parent is the caller,
        // not necessarily the textual enclosing function.
        for (var body = scope; !ReferenceEquals(body, script);)
        {
            if (body.Parent is not FunctionDefinitionAst
                {
                    IsFilter: false, IsWorkflow: false,
                    Parent: NamedBlockAst { Parent: ScriptBlockAst enclosing } block
                } owner ||
                !ReferenceEquals(owner.Body, body) || !IsBodyBlock(enclosing, block, allowNamedBlocks) ||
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

    private static bool IsBodyBlock(ScriptBlockAst scope, NamedBlockAst block, bool allowNamedBlocks) =>
        block.Unnamed ? ReferenceEquals(scope.EndBlock, block) : allowNamedBlocks && scope.DynamicParamBlock is null &&
            PhaseOf(block) is Phase.Begin or Phase.Process or Phase.End or Phase.Clean;

    private static Phase PhaseOf(NamedBlockAst block) => block.BlockKind switch
    {
        TokenKind.Begin => Phase.Begin,
        TokenKind.Process => Phase.Process,
        TokenKind.End => Phase.End,
        TokenKind.Clean => Phase.Clean,
        _ => Phase.Other
    };

    private static Ast? DirectChildInScope(Ast node, ScriptBlockAst scope)
    {
        // Arbitrary script blocks can be evaluated in the current scope.
        for (var parent = node.Parent; parent is not null; node = parent, parent = parent.Parent)
        {
            if (ReferenceEquals(parent, scope))
            {
                return node;
            }
            if (parent is ScriptBlockAst { Parent: FunctionDefinitionAst owner } body && ReferenceEquals(owner.Body, body))
            {
                return null;
            }
        }
        return null;
    }

    private enum Phase { Other, Begin, Process, End, Clean }

    internal static bool ChangesCommandBindings(Ast node)
    {
        if (node is AssignmentStatementAst assignment && assignment.Left.Find(static candidate =>
            candidate is VariableExpressionAst target && IsCommandDrive(target.VariablePath.UserPath), searchNestedScriptBlocks: false) is not null)
        {
            return true;
        }
        if (node is not CommandAst command || command.GetCommandName() is not { } name)
        {
            return false;
        }
        return name[(name.LastIndexOf('\\') + 1)..].ToUpperInvariant() switch
        {
            "SET-ALIAS" or "SAL" or "NEW-ALIAS" or "NAL" or "IMPORT-ALIAS" or "IPAL" or "REMOVE-ALIAS" or "RAL" or
            "IMPORT-MODULE" or "IPMO" or "REMOVE-MODULE" or "RMO" or "INVOKE-EXPRESSION" or "IEX" => true,
            "SET-ITEM" or "SI" or "NEW-ITEM" or "NI" or "COPY-ITEM" or "CPI" or "CP" or "COPY" or
            "MOVE-ITEM" or "MI" or "MV" or "MOVE" or "RENAME-ITEM" or "RNI" or "REN" or
            "REMOVE-ITEM" or "RI" or "RM" or "DEL" or "ERASE" or "RD" or "RMDIR" or "CLEAR-ITEM" or "CLI" =>
                command.CommandElements.Skip(1).OfType<StringConstantExpressionAst>().Any(element => IsCommandDrive(element.Value)),
            _ => false
        };
    }

    private static bool IsCommandDrive(string path) => path.StartsWith("Function:", StringComparison.OrdinalIgnoreCase) ||
        path.StartsWith("Alias:", StringComparison.OrdinalIgnoreCase);
}
