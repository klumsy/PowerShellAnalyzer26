using System.Management.Automation;
using System.Management.Automation.Language;

namespace PowerShellAnalyzer.PowerShell;

internal static partial class SourceOutputCompletion
{
    private static readonly HashSet<string> ReservedIterationVariables = new(StringComparer.OrdinalIgnoreCase)
    {
        "_", "PSItem", "foreach", "switch", "input", "PSScriptRoot"
    };

    private static (CommandAst? Producer, CommandAst[] Stages, VariablePath? SourceVariable,
        AssignmentStatementAst? Literal, CommandAst[]? Mutations, RecordCapture? Capture, VariablePath? InputVariable)? FindForEachInput(
        MemberExpressionAst access, VariableExpressionAst item, Func<VariablePath, bool> hasLiveVariable)
    {
        if (item.Splatted || !item.VariablePath.IsUnqualified || !CommandSignatureContext.IsBareName(item.VariablePath.UserPath))
            return null;

        Ast current = access;
        for (var depth = 0; depth < 16 && current.Parent is { } parent; depth++)
        {
            if (parent is StatementBlockAst { Parent: ForEachStatementAst loop } body && ReferenceEquals(loop.Body, body) &&
                current is StatementAst statement && body.Statements.Contains(statement))
                return ReadForEachInput(loop, body, statement);
            if (!IsLeadingRead(parent, current)) return null;
            current = parent;
        }
        return null;

        (CommandAst?, CommandAst[], VariablePath?, AssignmentStatementAst?, CommandAst[]?, RecordCapture?, VariablePath?)? ReadForEachInput(
            ForEachStatementAst loop, StatementBlockAst body, StatementAst use)
        {
            if (!IsOrdinaryForEach(loop) || !SameItem(loop.Variable) || hasLiveVariable(item.VariablePath) ||
                DraftMethodReceiver.FindBody(loop) is not { } scope || body.Traps is { Count: > 0 } ||
                (scope.Scope.ParamBlock?.Parameters ?? scope.Function?.Parameters)?.Any(p => SameItem(p.Name)) == true ||
                scope.Block.Find(node => node is AssignmentStatementAst { Left: AttributedExpressionAst left } &&
                    left.Find(ast => ast is VariableExpressionAst variable && SameItem(variable), true) is not null, true) is not null)
                return null;

            // The loop rebinds its item, but an earlier statement in the current iteration can still replace it.
            foreach (var before in body.Statements.TakeWhile(statement => !ReferenceEquals(statement, use)))
                if (!WorkspaceModuleExports.IsLiteralInitializer(before) ||
                    before is AssignmentStatementAst { Left: VariableExpressionAst variable } && SameItem(variable)) return null;

            if (GetForEachInputPipeline(loop) is not { } input) return null;
            if (FromPipeline(input, input.PipelineElements.Count) is { } producer)
                return (producer.Producer, producer.Stages, null, null, null, null, null);
            if (input.PipelineElements[0] is CommandExpressionAst { Expression: VariableExpressionAst collection } &&
                !SameItem(collection) && FromAssignedInput(input, input.PipelineElements.Count, hasLiveVariable, loop, allowLiteral: true) is { } saved)
                return (saved.Producer, saved.Stages, saved.Source, saved.Literal, saved.Mutations, saved.Capture, saved.InputVariable);
            return null;
        }

        bool SameItem(VariableExpressionAst variable)
        {
            var path = variable.VariablePath.UserPath.AsSpan();
            return path[(path.LastIndexOf(':') + 1)..].Equals(item.VariablePath.UserPath, StringComparison.OrdinalIgnoreCase);
        }
    }

    internal static bool IsLeadingRead(Ast parent, Ast current) => parent switch
    {
        CommandExpressionAst { Redirections.Count: 0 } expression => ReferenceEquals(expression.Expression, current),
        PipelineAst { Background: false, PipelineElements: [var first, ..] } => ReferenceEquals(first, current),
        ParenExpressionAst paren => ReferenceEquals(paren.Pipeline, current),
        AssignmentStatementAst { Operator: TokenKind.Equals, Left: VariableExpressionAst } set => ReferenceEquals(set.Right, current),
        BinaryExpressionAst binary => ReferenceEquals(binary.Left, current),
        IfStatementAst condition => ReferenceEquals(condition.Clauses[0].Item1, current),
        CommandAst { InvocationOperator: TokenKind.Unknown, Redirections.Count: 0,
            CommandElements: [StringConstantExpressionAst { StringConstantType: StringConstantType.BareWord }, ..] } command
            when current is CommandElementAst argument && command.CommandElements.IndexOf(argument) is > 0 and var index =>
                command.CommandElements.Skip(1).Take(index - 1).All(element => element is ConstantExpressionAst or CommandParameterAst { Argument: null or ConstantExpressionAst }),
        CommandParameterAst { Argument: { } value } => ReferenceEquals(value, current),
        _ => false
    };

    private static bool IsOrdinaryForEach(ForEachStatementAst loop) => loop is
    {
        Flags: ForEachFlags.None, ThrottleLimit: null, Variable: { Splatted: false, VariablePath.IsUnqualified: true }
    } && !ReservedIterationVariables.Contains(loop.Variable.VariablePath.UserPath);

    private static PipelineAst? GetForEachInputPipeline(ForEachStatementAst loop) => loop.Condition switch
    {
        PipelineAst { Background: false, PipelineElements: [CommandExpressionAst { Redirections.Count: 0, Expression: var expression }] } pipeline =>
            CalculatedPipelineCompletion.ResultPipeline(expression) ?? pipeline,
        PipelineAst { Background: false } pipeline => pipeline,
        _ => null
    };

    private static ForEachStatementAst? FindDirectForEachProducer(PipelineAst producer, NamedBlockAst block)
    {
        Ast? owner = producer.Parent switch
        {
            ForEachStatementAst direct => direct,
            ParenExpressionAst { Parent: CommandExpressionAst { Parent: PipelineAst { Parent: ForEachStatementAst loop } } } => loop,
            StatementBlockAst { Parent: ArrayExpressionAst
                { Parent: CommandExpressionAst { Parent: PipelineAst { Parent: ForEachStatementAst loop } } } } => loop,
            _ => null
        };
        return owner is ForEachStatementAst loopOwner && ReferenceEquals(loopOwner.Parent, block) && IsOrdinaryForEach(loopOwner) &&
            ReferenceEquals(GetForEachInputPipeline(loopOwner), producer) ? loopOwner : null;
    }
}
