using System.Management.Automation.Language;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.PowerShell;

internal static class BufferDefinitionResolver
{
    public static BufferDefinitionLocation? Resolve(string source, int caret, DotSourcedDefinitionRequest? workspace,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if ((uint)caret > (uint)source.Length ||
            PowerShellScriptParseService.ParseGuardedEditorSource(source, out var tokens, out var errors) is not { } script ||
            tokens.Any(token => token.Kind is TokenKind.Comment or TokenKind.StringLiteral or TokenKind.StringExpandable or
                TokenKind.HereStringLiteral or TokenKind.HereStringExpandable &&
                token.Extent.StartOffset <= caret && caret < token.Extent.EndOffset) ||
            script.Find(node => node is CommandAst { InvocationOperator: TokenKind.Unknown, CommandElements: [StringConstantExpressionAst
                { StringConstantType: StringConstantType.BareWord } name, ..] } && name.Extent.StartOffset <= caret &&
                caret <= name.Extent.EndOffset && name.Value == name.Extent.Text && CommandSignatureContext.IsBareName(name.Value),
                searchNestedScriptBlocks: true) is not CommandAst command)
        {
            return null;
        }

        cancellationToken.ThrowIfCancellationRequested();
        var commandName = command.GetCommandName()!;
        var nodes = EditorDraftScope.FindScopeNodes(script).ToArray();
        var callName = command.CommandElements[0].Extent;
        if (errors.Any(error => error.Extent.StartOffset < callName.EndOffset && error.Extent.EndOffset >= callName.StartOffset) ||
            EditorDraftScope.Find(script, command, nodes, tokens, errors) is not { } scope ||
            nodes.OfType<FunctionDefinitionAst>().Where(definition => scope.MayPrecede(definition) &&
                CommandSignatureContext.UnqualifiedName(definition).Equals(commandName, StringComparison.OrdinalIgnoreCase))
                .Take(2).ToArray() is not [var declaration] ||
            CommandSignatureContext.GetFunctionNameToken(declaration, tokens) is not { } nameToken ||
            !scope.IsVerifiedDeclaration(declaration, nameToken, allowFilter: true) ||
            script.Find(node => scope.MayRunBeforeCall(node) && ChangesCommandBindings(node), searchNestedScriptBlocks: true) is not null)
        {
            return null;
        }

        var location = new BufferDefinitionLocation(nameToken.Text, nameToken.Extent.StartOffset);
        if (!scope.HasPrecedingDotInvocation)
        {
            return location;
        }

        // A source-only jump after imports is valid only for the existing verified declarative prologue.
        return workspace is not null && workspace.Caller.Text == source && workspace.CaretOffset == caret &&
            DotSourcedDefinitionResolver.ReadVerifiedBufferImports(workspace, script,
                nodes.OfType<CommandAst>().Where(scope.MayRunBeforeCall).ToArray(), errors, cancellationToken) is { } graph &&
            graph.IsCurrent(cancellationToken)
            ? location with { ImportWitness = DotSourcedDefinitionResolver.CreateWitness(graph) }
            : null;
    }

    private static bool ChangesCommandBindings(Ast node)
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
