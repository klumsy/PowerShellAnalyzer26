using System.Management.Automation;
using System.Management.Automation.Language;

namespace PowerShellAnalyzer.PowerShell;

internal static partial class SourceOutputCompletion
{
    private static AssignedOutput? ReadOutVariableOutput(Ast use, VariableExpressionAst receiver, CommandAst[] downstream,
        Func<VariablePath, bool> hasLiveVariable)
    {
        var name = receiver.VariablePath.UserPath;
        if (!IsCaptureVariableName(name) ||
            CalculatedPipelineCompletion.FindUnboundReceiverScope(use, receiver, hasLiveVariable) is not { } scope)
            return null;

        for (var index = scope.Index - 1; index >= 0 && scope.Index - index <= 16; index--)
        {
            var statement = scope.Block.Statements[index];
            if (statement is AssignmentStatementAst { Left: VariableExpressionAst target } &&
                CalculatedPipelineCompletion.SameVariableName(target, name))
                return null;
            if (statement is FunctionDefinitionAst { IsWorkflow: false } || WorkspaceModuleExports.IsLiteralInitializer(statement))
                continue;

            // Do not search through an unknown command, member mutation, or control flow.
            var pipeline = statement switch
            {
                PipelineAst direct => direct,
                AssignmentStatementAst { Operator: TokenKind.Equals, Left: VariableExpressionAst { VariablePath.IsUnqualified: true } } assignment
                    => CalculatedPipelineCompletion.AssignedPipeline(assignment),
                _ => null
            };
            if (pipeline is not { Background: false, PipelineElements.Count: > 0 and <= 16 } ||
                !TryReadOutVariable(pipeline, name, out var capture, out var option, out var boundary) ||
                ReadStages(pipeline, pipeline.PipelineElements.Count, boundary - 1) is not { } suffix)
                return null;

            if (FromPipeline(pipeline, boundary) is { } source)
                return new(source.Producer, [.. source.Stages, .. downstream], receiver.VariablePath,
                    Capture: new(capture, option, suffix, StoredList: true));
            if (FromAssignedInput(pipeline, boundary, hasLiveVariable, allowLiteral: true, allowOutVariable: false) is not { } upstream ||
                Names.Equals(upstream.Source.UserPath, name))
                return null;
            return new(upstream.Producer, [.. upstream.Stages, .. downstream], receiver.VariablePath, upstream.Literal, upstream.Mutations,
                new(capture, option, suffix, StoredList: true, InputVariable: upstream.Source));
        }
        return null;
    }

    private static bool TryReadOutVariable(PipelineAst pipeline, string name, out CommandAst capture,
        out CommandParameterAst option, out int boundary)
    {
        capture = null!;
        option = null!;
        boundary = 0;
        for (var index = 0; index < pipeline.PipelineElements.Count; index++)
        {
            if (pipeline.PipelineElements[index] is not CommandAst command) continue;
            if (EditorDraftScope.HasUncertainParameters(command)) return false;

            for (var offset = 1; offset < command.CommandElements.Count; offset++)
            {
                if (command.CommandElements[offset] is not CommandParameterAst parameter) continue;
                if (IsPossiblePipelineVariableParameter(parameter.ParameterName)) return false;
                var exact = Names.Equals(parameter.ParameterName, "OutVariable") || Names.Equals(parameter.ParameterName, "ov");
                if (!exact && !"OutVariable".StartsWith(parameter.ParameterName, StringComparison.OrdinalIgnoreCase)) continue;
                if (!exact || boundary != 0 ||
                    ReadCaptureVariableName(parameter.Argument ?? (++offset < command.CommandElements.Count
                        ? command.CommandElements[offset] as ExpressionAst : null)) is not { } literal || !Names.Equals(literal, name))
                    return false;
                capture = command;
                option = parameter;
                boundary = index + 1;
            }
        }
        return boundary > 0;
    }
}
