using System.Management.Automation;
using System.Management.Automation.Language;

namespace PowerShellAnalyzer.PowerShell;

internal static partial class SourceOutputCompletion
{
    private sealed record NoteArguments(ExpressionAst? Input, bool PassThru, bool Force,
        string? Name, ExpressionAst Value);

    private sealed record AssignedOutput(CommandAst? Producer, CommandAst[] Stages, VariablePath Source,
        AssignmentStatementAst? Literal = null, CommandAst[]? Mutations = null, RecordCapture? Capture = null,
        VariablePath? InputVariable = null);

    private static AssignedOutput? ReadAssignedOutput(Ast use, VariableExpressionAst receiver, CommandAst[] stages,
        Func<VariablePath, bool> hasLiveVariable, bool allowLiteral = false)
    {
        var mutations = new List<CommandAst>();
        if (CalculatedPipelineCompletion.FindPriorAssignment(use, receiver, hasLiveVariable, CollectMutation) is not { } assignment)
            return null;
        mutations.Reverse();
        var writes = mutations.ToArray();
        if (CalculatedPipelineCompletion.AssignedPipeline(assignment) is { } pipeline)
        {
            if (FromPipeline(pipeline, pipeline.PipelineElements.Count) is { } upstream)
                return new(upstream.Producer, [.. upstream.Stages, .. writes, .. stages], receiver.VariablePath, Mutations: writes);

            // Follow one literal input assignment. Both variable names stay in the binding witness.
            if (pipeline.PipelineElements[0] is CommandExpressionAst { Redirections.Count: 0, Expression: VariableExpressionAst input } &&
                !SameReceiver(input) && WorkspaceModuleFolderLoad.IsOrdinaryLoaderVariable(receiver.VariablePath.UserPath) &&
                WorkspaceModuleFolderLoad.IsOrdinaryLoaderVariable(input.VariablePath.UserPath) &&
                ReadStages(pipeline, pipeline.PipelineElements.Count) is { Length: > 0 } selection &&
                selection.All(CanFollowStoredRowStage) &&
                CalculatedPipelineCompletion.FindPriorAssignment(assignment, input, hasLiveVariable,
                    statement => IsStoredRecordInitializer(statement, CancellationToken.None)) is { } literal &&
                LiteralInitializer(literal) is not null)
                return new(selection[0], [.. selection, .. writes, .. stages], receiver.VariablePath, literal, writes,
                    InputVariable: input.VariablePath);
        }
        if (SourceRecordOutput.IsControlFlowAssignment(assignment.Right))
            return writes.Length == 0 ? new(null, stages, receiver.VariablePath, assignment) : null;
        if (!WorkspaceModuleFolderLoad.IsOrdinaryLoaderVariable(receiver.VariablePath.UserPath) || LiteralInitializer(assignment) is null ||
            mutations.Count == 0 && !allowLiteral && !stages.Any(command => ReadNoteArguments(command) is not null))
            return null;
        var combined = writes.Concat(stages).ToArray();
        return new(combined.FirstOrDefault(), combined, receiver.VariablePath, assignment, writes);

        bool CollectMutation(StatementAst statement)
        {
            if (allowLiteral && IsStoredRecordInitializer(statement, CancellationToken.None)) return true;
            if (statement is not PipelineAst { Background: false } pipe) return false;
            CommandAst? result = pipe.PipelineElements switch
            {
                [CommandExpressionAst { Redirections.Count: 0, Expression: VariableExpressionAst variable }, CommandAst command]
                    when SameReceiver(variable) && ReadNoteArguments(command) is { Input: null, PassThru: false } => command,
                [CommandAst direct] when ReadNoteArguments(direct) is { Input: VariableExpressionAst input, PassThru: false } &&
                    SameReceiver(input) => direct,
                _ => null
            };
            if (result is null) return false;
            mutations.Add(result);
            return true;
        }

        bool SameReceiver(VariableExpressionAst variable) => !variable.Splatted && variable.VariablePath.IsUnqualified &&
            Names.Equals(variable.VariablePath.UserPath, receiver.VariablePath.UserPath);
    }

    private static bool IsSimpleRowSelection(CommandAst command) =>
        CalculatedPipelineCompletion.TryReadSelectArguments(command, out var args) &&
        args is { Properties: null, Exclude: null, Expand: null, Rows.ChangesMembership: true };

    private static bool CanFollowStoredRowStage(CommandAst command) => IsSimpleRowSelection(command) ||
        command.GetCommandName() is { } name && (Names.Equals(Unqualified(name), "Sort-Object") && ReadIntegerSort(command) is not null ||
            (Names.Equals(Unqualified(name), "Where-Object") || Names.Equals(name, "where") || name == "?") &&
                IsStoredRowFilter(command));

    private static ExpressionAst? LiteralInitializer(AssignmentStatementAst assignment) => ReadInitializerExpression(assignment) is
        (ConvertExpressionAst or ArrayExpressionAst or ArrayLiteralAst) and var literal ? literal : null;

    private static bool IsStoredRecordInitializer(StatementAst statement, CancellationToken token) => statement is AssignmentStatementAst
        { Operator: TokenKind.Equals, Left: VariableExpressionAst { Splatted: false, VariablePath.IsUnqualified: true } target } assignment &&
        WorkspaceModuleFolderLoad.IsOrdinaryLoaderVariable(target.VariablePath.UserPath) && LiteralInitializer(assignment) is { } literal &&
        SourceRecordOutput.ReadLiteralInput(literal, token, allowEmptyRecords: true) is not null;

    private static SourceRecordOutput.Output? ReadAssignedLiteral(ScriptBlockAst script, AssignmentStatementAst assignment,
        CancellationToken token)
    {
        if (script.UsingStatements.Count != 0 || script.ParamBlock is not null || script.Attributes.Count != 0 ||
            DraftMethodReceiver.FindBody(assignment) is not { } scope || !ReferenceEquals(scope.Scope, script) ||
            scope.Block.Traps is { Count: > 0 } ||
            !scope.Block.Statements.Take(scope.Index).All(statement => WorkspaceModuleExports.IsLiteralInitializer(statement) ||
                statement is FunctionDefinitionAst { IsWorkflow: false } ||
                IsStoredRecordInitializer(statement, token) ||
                SourceRecordOutput.GetEmittingLoop(assignment.Right) is not null && SourceRecordOutput.IsLoopLiteralInitializer(statement, token)))
            return null;
        if (SourceRecordOutput.IsControlFlowAssignment(assignment.Right))
            return SourceRecordOutput.ReadControlFlowAssignment(assignment.Right, token);
        return SourceRecordOutput.UsesBuiltinRecordCasts(script) && LiteralInitializer(assignment) is { } literal
            ? SourceRecordOutput.ReadLiteralInput(literal, token, allowEmptyRecords: true) : null;
    }

    private static NoteArguments? ReadNoteArguments(CommandAst command)
    {
        if (command is not { InvocationOperator: TokenKind.Unknown, Redirections.Count: 0,
            CommandElements: [StringConstantExpressionAst { StringConstantType: StringConstantType.BareWord }, ..] }) return null;

        var named = new Dictionary<string, ExpressionAst>(Names);
        var positional = new Queue<ExpressionAst>();
        var switches = new Dictionary<string, bool>(Names);
        var elements = command.CommandElements;
        for (var index = 1; index < elements.Count; index++)
        {
            if (elements[index] is not CommandParameterAst parameter)
            {
                if (elements[index] is not ExpressionAst expression || expression is VariableExpressionAst { Splatted: true }) return null;
                positional.Enqueue(expression);
                continue;
            }
            var name = parameter.ParameterName;
            if (Names.Equals(name, "Force") || Names.Equals(name, "PassThru"))
            {
                var on = parameter.Argument is null || parameter.Argument is VariableExpressionAst yes && IsSwitchValue(yes, "true");
                if (!on && (parameter.Argument is not VariableExpressionAst no || !IsSwitchValue(no, "false")) ||
                    !switches.TryAdd(name, on)) return null;
                continue;
            }
            var value = parameter.Argument;
            if (value is null && ++index < elements.Count) value = elements[index] as ExpressionAst;
            if (value is null || value is VariableExpressionAst { Splatted: true } || !named.TryAdd(name, value)) return null;
        }

        named.Remove("InputObject", out var input);
        var passThru = switches.GetValueOrDefault("PassThru");
        var force = switches.GetValueOrDefault("Force");
        if (named.Remove("NotePropertyMembers", out var map) || named.Count == 0 && positional.Count == 1 &&
            positional.Peek() is HashtableAst or ConvertExpressionAst && positional.TryDequeue(out map))
            return named.Count == 0 && positional.Count == 0 ? new(input, passThru, force, null, map!) : null;

        if (named.Remove("MemberType", out var kind) || !named.ContainsKey("NotePropertyName") && positional.Count >= 3 &&
            positional.Peek() is StringConstantExpressionAst memberType && Names.Equals(memberType.Value, "NoteProperty") &&
            positional.TryDequeue(out kind))
        {
            if (kind is not StringConstantExpressionAst literal || !Names.Equals(literal.Value, "NoteProperty")) return null;
            return ReadPair("Name", "Value");
        }
        return ReadPair("NotePropertyName", "NotePropertyValue");

        NoteArguments? ReadPair(string nameParameter, string valueParameter) =>
            (named.Remove(nameParameter, out var name) || positional.TryDequeue(out name)) &&
            (named.Remove(valueParameter, out var value) || positional.TryDequeue(out value)) &&
            named.Count == 0 && positional.Count == 0 && name is StringConstantExpressionAst literal &&
            SourceRecordOutput.IsStoredFieldName(literal.Value) ? new(input, passThru, force, literal.Value, value!) : null;

        static bool IsSwitchValue(VariableExpressionAst variable, string value) => !variable.Splatted &&
            variable.VariablePath.IsUnqualified && Names.Equals(variable.VariablePath.UserPath, value);
    }

    private static SourceRecordOutput.Fields? ReadNotes(NoteArguments arguments, CancellationToken token)
    {
        if (SourceRecordOutput.ReadStoredLiteral(arguments.Value, token) is not { } value) return null;
        return arguments.Name is { } name ? new(new Dictionary<string, SourceRecordOutput.Value>(Names) { [name] = value }) :
            value is SourceRecordOutput.Fields { IsDictionary: true, Members.Count: > 0 and <= 32 } fields ? fields : null;
    }
}
