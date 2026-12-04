using System.Collections;
using System.Collections.ObjectModel;
using System.Management.Automation;
using System.Management.Automation.Language;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.PowerShell;

internal static partial class SourceOutputCompletion
{
    private sealed record CollectionStep(string Name, ScriptBlockExpressionAst Callback, ExpressionAst Body, bool IsFilter,
        WhereOperatorSelectionMode Mode, int? Maximum);

    private sealed record CollectionRead(Type InputType, CollectionStep[] Steps, bool AtCallback,
        ExpressionAst? Literal = null, Ast? LiteralSite = null, VariablePath? ResultVariable = null);

    private static Slot? FromCollectionCallback(ExpressionAst access, int start, int length, string prefix, bool quoted,
        IReadOnlyList<PathStep>? path, Func<VariablePath, bool> hasLiveVariable)
    {
        for (Ast? node = access; node is not null; node = node.Parent)
        {
            if (node is not ScriptBlockAst block) continue;
            if (block.Parent is not ScriptBlockExpressionAst { Parent: InvokeMemberExpressionAst call } callback ||
                ReadCollectionStep(call) is not { } method || !ReferenceEquals(callback, method.Callback)) return null;

            ExpressionAst use = call;
            for (var depth = 0; depth < 4 && use.Parent is InvokeMemberExpressionAst outer &&
                ReferenceEquals(outer.Expression, use) && ReadCollectionStep(outer) is not null; depth++)
                use = outer;
            return FromCollectionMethod(call, FollowReceiverSuffix(use), start, length, prefix, quoted, path,
                rootIndex: null, atCallback: true, hasLiveVariable);
        }
        return null;
    }

    private static Slot? FromCollectionMethod(InvokeMemberExpressionAst call, Ast use, int start, int length, string prefix,
        bool quoted, IReadOnlyList<PathStep>? path, int? rootIndex, bool atCallback, Func<VariablePath, bool> hasLiveVariable)
    {
        var methods = new List<CollectionStep>();
        ExpressionAst input = call;
        while (input is InvokeMemberExpressionAst method)
        {
            if (methods.Count == 4 || ReadCollectionStep(method) is not { } step) return null;
            methods.Add(step);
            input = method.Expression;
        }
        methods.Reverse();
        var read = new CollectionRead(typeof(object[]), methods.ToArray(), atCallback);

        if (input is ArrayExpressionAst array && CalculatedPipelineCompletion.ResultPipeline(array) is { } pipeline &&
            FromPipeline(pipeline, pipeline.PipelineElements.Count) is { } produced)
            return new(produced.Producer, start, length, prefix, null, produced.Stages, quoted, Path: path,
                RootIndex: rootIndex, Collection: read);

        if (input is VariableExpressionAst { Splatted: false, VariablePath.IsUnqualified: true } variable)
        {
            var assigned = ReadAssignedOutput(use, variable, [], hasLiveVariable) ?? ReadStoredOutput(use, variable, [], hasLiveVariable);
            if (assigned is { Mutations: null or { Length: 0 } } &&
                (assigned.Capture is { StoredList: true } || assigned.Capture is null && IsMaterializedArray(assigned.Producer)))
            {
                if (assigned.Capture is { StoredList: true }) read = read with { InputType = typeof(ArrayList) };
                return FromAssignment(assigned, start, length, prefix, null, quoted, path, rootIndex) with { Collection = read };
            }
            if (assigned is not null ||
                CalculatedPipelineCompletion.FindPriorAssignment(use, variable, hasLiveVariable) is not { } assignment)
                return null;
            return ReadCollectionInitializer(assignment) is { } initializer ? FromLiteral(initializer, assignment, variable.VariablePath) : null;
        }

        // A simple parenthesized comma list still has a known array type.
        if (input is ParenExpressionAst { Pipeline: PipelineAst { Background: false,
            PipelineElements: [CommandExpressionAst { Redirections.Count: 0, Expression: ArrayLiteralAst literal }] } })
            input = literal;
        return FromLiteral(input, use, null);

        Slot? FromLiteral(ExpressionAst expression, Ast site, VariablePath? source) =>
            expression is ArrayExpressionAst or ArrayLiteralAst
                ? new(null, start, length, prefix, null, [], quoted, source, path, rootIndex,
                    Collection: read with { Literal = expression, LiteralSite = site })
                : null;
    }

    private static Slot? FromStoredCollectionResult(VariableExpressionAst variable, Ast use, int start, int length, string prefix,
        bool quoted, IReadOnlyList<PathStep>? path, int? rootIndex, Func<VariablePath, bool> hasLiveVariable)
    {
        if (CalculatedPipelineCompletion.FindPriorAssignment(use, variable, hasLiveVariable) is not { } assignment ||
            ReadCollectionInitializer(assignment) is not InvokeMemberExpressionAst call ||
            FromCollectionMethod(call, assignment, start, length, prefix, quoted, path, rootIndex, atCallback: false, hasLiveVariable)
                is not { Collection: { } read } result)
            return null;
        return result with { Collection = read with { ResultVariable = variable.VariablePath } };
    }

    private static ExpressionAst? ReadCollectionInitializer(AssignmentStatementAst statement) => statement.Right switch
    {
        CommandExpressionAst { Redirections.Count: 0, Expression: var expression } => expression,
        PipelineAst { Background: false, PipelineElements: [CommandExpressionAst { Redirections.Count: 0,
            Expression: var expression }] } => expression,
        _ => null
    };

    private static CollectionStep? ReadCollectionStep(InvokeMemberExpressionAst call)
    {
        if (call is not { Static: false, NullConditional: false, GenericTypeArguments: null or { Count: 0 },
            Member: StringConstantExpressionAst member, Arguments: [ScriptBlockExpressionAst callback, ..] arguments } ||
            PowerShellCollectionSignatures.CanonicalName(member.Value) is not { } name ||
            CalculatedPipelineCompletion.ReadSingleCallbackExpression(callback) is not { } body ||
            !CalculatedPipelineCompletion.IsPassiveCollectionCallback(body))
            return null;

        if (name is "ForEach" or "PSForEach")
            return arguments.Count == 1 ? new(name, callback, body, false, default, null) : null;
        var mode = WhereOperatorSelectionMode.Default;
        if (arguments.Count > 3 || arguments.Count > 1 && !ReadWhereMode(arguments[1], out mode)) return null;
        var count = 0;
        if (arguments.Count == 3)
        {
            if (arguments[2] is not ConstantExpressionAst { Value: int and >= 0 and var value }) return null;
            count = value;
        }
        int? maximum = mode is WhereOperatorSelectionMode.First or WhereOperatorSelectionMode.Last ? Math.Max(1, count) :
            mode == WhereOperatorSelectionMode.Default && count > 0 ? count : null;
        return new(name, callback, body, true, mode, maximum);
    }

    private static bool ReadWhereMode(ExpressionAst value, out WhereOperatorSelectionMode mode)
    {
        switch (value)
        {
            case StringConstantExpressionAst text:
                return Enum.TryParse(text.Value, ignoreCase: true, out mode) && Enum.IsDefined(mode);
            case ConstantExpressionAst { Value: int number }:
                mode = (WhereOperatorSelectionMode)number;
                return Enum.IsDefined(mode);
            default:
                mode = default;
                return false;
        }
    }

    private static SourceRecordOutput.Output? ReadLiteralCollection(ScriptBlockAst script, CollectionRead read, CancellationToken token)
    {
        if (read is not { Literal: { } literal, LiteralSite: { } site } ||
            script.UsingStatements.Count != 0 || !SourceRecordOutput.UsesBuiltinRecordCasts(script) ||
            DraftMethodReceiver.FindBody(site) is not { } scope ||
            !scope.Block.Statements.Take(scope.Index).All(statement => WorkspaceModuleExports.IsLiteralInitializer(statement) ||
                statement is FunctionDefinitionAst { IsWorkflow: false }))
            return null;
        return SourceRecordOutput.ReadLiteralInput(literal, token, allowDictionaryRecords: true);
    }

    private static (Shape.Record Shape, IDefinitionDiskWitness Witness)? ProjectCollection(Shape shape, CollectionRead read,
        IDefinitionDiskWitness witness, Func<IDefinitionDiskWitness, Type, string, IDefinitionDiskWitness?> watch, CancellationToken token)
    {
        if (shape is not Shape.Record rows) return null;
        var type = read.InputType;
        for (var index = 0; index < read.Steps.Length; index++)
        {
            token.ThrowIfCancellationRequested();
            var step = read.Steps[index];
            if (watch(witness, type, step.Name) is not { } method) return null;
            witness = method;
            if (read.AtCallback && index == read.Steps.Length - 1) return (rows, witness);
            if (step.Mode == WhereOperatorSelectionMode.Split) return null;
            if (step.IsFilter)
                rows = rows with { ExactRows = null, MaxRecords = Math.Min(rows.MaxRecords, step.Maximum ?? int.MaxValue) };
            else if (ApplyForEachProjection(rows, (step.Body, false), token) is { } projected)
                rows = projected;
            else return null;
            type = typeof(Collection<PSObject>);
        }
        return (rows, witness);
    }
}
