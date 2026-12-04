using System.Management.Automation;
using System.Management.Automation.Language;

namespace PowerShellAnalyzer.PowerShell;

internal static partial class SourceOutputCompletion
{
    private static AssignedOutput? ReadStoredOutput(Ast use, VariableExpressionAst receiver, CommandAst[] downstream,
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
                !TryReadStoredCapture(pipeline, name, out var capture, out var option, out var kind, out var boundary) ||
                ReadStages(pipeline, pipeline.PipelineElements.Count, boundary - 1) is not { } suffix)
                return null;

            if (FromPipeline(pipeline, boundary) is { } source)
                return new(source.Producer, [.. source.Stages, .. downstream], receiver.VariablePath,
                    Capture: new(capture, option, suffix, kind));
            if (FromAssignedInput(pipeline, boundary, hasLiveVariable, allowLiteral: true, allowStoredCapture: false) is not { } upstream ||
                Names.Equals(upstream.Source.UserPath, name))
                return null;
            return new(upstream.Producer, [.. upstream.Stages, .. downstream], receiver.VariablePath, upstream.Literal, upstream.Mutations,
                new(capture, option, suffix, kind, InputVariable: upstream.Source), upstream.InputVariable);
        }
        return null;
    }

    private static bool TryReadStoredCapture(PipelineAst pipeline, string name, out CommandAst capture,
        out CommandParameterAst option, out CaptureKind kind, out int boundary)
    {
        capture = null!;
        option = null!;
        kind = default;
        boundary = 0;
        for (var index = 0; index < pipeline.PipelineElements.Count; index++)
        {
            if (pipeline.PipelineElements[index] is not CommandAst command) continue;
            if (EditorDraftScope.HasUncertainParameters(command)) return false;

            // This is only a syntactic candidate. The shape walk must prove the exact Tee cmdlet.
            if (ReadTeeVariableArgument(command) is { } tee)
            {
                if (boundary != 0 || !Names.Equals(tee.Name, name)) return false;
                capture = command;
                option = tee.Parameter;
                kind = CaptureKind.Tee;
                boundary = index + 1;
                continue;
            }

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
                kind = CaptureKind.OutVariable;
                boundary = index + 1;
            }
        }
        return boundary > 0;
    }

    internal static (CommandParameterAst Parameter, string Name)? ReadTeeVariableArgument(CommandAst command)
    {
        if (command is not { InvocationOperator: TokenKind.Unknown, Redirections.Count: 0 }) return null;
        var elements = command.CommandElements;
        var (option, argument) = elements switch
        {
            [_, CommandParameterAst { Argument: { } value } parameter] => (parameter, value),
            [_, CommandParameterAst { Argument: null } parameter, ExpressionAst value] => (parameter, value),
            _ => (null, null)
        };
        return option is not null && Names.Equals(option.ParameterName, "Variable") &&
            ReadCaptureVariableName(argument) is { } name ? (option, name) : null;
    }
}
