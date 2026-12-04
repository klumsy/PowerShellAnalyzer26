using System.Management.Automation;
using System.Management.Automation.Language;
using Microsoft.PowerShell.Commands;

namespace PowerShellAnalyzer.PowerShell;

internal static partial class SourceOutputCompletion
{
    private enum CaptureKind { Pipeline, OutVariable, Tee }

    private sealed record RecordCapture(CommandAst Command, CommandParameterAst Parameter, CommandAst[] Bridges,
        CaptureKind Kind = CaptureKind.Pipeline, VariablePath? InputVariable = null)
    {
        internal bool StoredList => Kind == CaptureKind.OutVariable;
    }

    private static Slot? FromPipelineVariable(ExpressionAst access, VariableExpressionAst variable, int start, int length,
        string prefix, bool quoted, Func<VariablePath, bool> hasLiveVariable)
    {
        var name = variable.VariablePath.UserPath;
        if (variable.Splatted || !variable.VariablePath.IsUnqualified || !IsCaptureVariableName(name) ||
            CalculatedPipelineCompletion.FindPipelineItemUse(variable, access, namedVariable: true) is not { } consumer ||
            consumer.IsSelectorOnly || consumer.IsSortKey ||
            consumer.Command.Parent is not PipelineAst { Background: false } pipeline ||
            hasLiveVariable(variable.VariablePath))
            return null;

        var end = pipeline.PipelineElements.IndexOf(consumer.Command);
        if (end is < 1 or > 15) return null;
        CommandAst? capture = null;
        CommandParameterAst? option = null;
        var captureIndex = -1;
        for (var index = 0; index <= end; index++)
        {
            if (pipeline.PipelineElements[index] is not CommandAst command) continue;
            if (EditorDraftScope.HasUncertainParameters(command)) return null;
            for (var offset = 1; offset < command.CommandElements.Count; offset++)
            {
                if (command.CommandElements[offset] is not CommandParameterAst parameter ||
                    !IsPossiblePipelineVariableParameter(parameter.ParameterName)) continue;
                if (capture is not null || index == end || !IsPipelineVariableParameter(parameter.ParameterName) ||
                    ReadCaptureVariableName(parameter.Argument ?? (++offset < command.CommandElements.Count
                        ? command.CommandElements[offset] as ExpressionAst : null)) is not { } declared || !Names.Equals(declared, name))
                    return null;
                capture = command;
                option = parameter;
                captureIndex = index;
            }
        }
        if (capture is null || option is null || ReadStages(pipeline, end, captureIndex) is not { } bridges) return null;

        // Infer the shape at the stage that named the variable, not at the callback's input.
        return FromConsumer(consumer, start, length, prefix, quoted, hasLiveVariable, captureIndex + 1) is { } source
            ? source with
            {
                IterationVariable = variable.VariablePath,
                Capture = new(capture, option, bridges)
            }
            : null;
    }

    private static bool IsCaptureVariableName(string name) =>
        name.Length is > 0 and <= 64 && char.IsAsciiLetter(name[0]) &&
        name.All(ch => char.IsAsciiLetterOrDigit(ch) || ch == '_') &&
        !ReservedIterationVariables.Contains(name) && name.ToUpperInvariant() is not ("NULL" or "TRUE" or "FALSE");

    internal static string? ReadCaptureVariableName(ExpressionAst? value) =>
        value is StringConstantExpressionAst
        {
            StringConstantType: StringConstantType.SingleQuoted or StringConstantType.DoubleQuoted or StringConstantType.BareWord,
            Value: var name
        } && IsCaptureVariableName(name) ? name : null;

    private static bool IsPipelineVariableParameter(string name) => Names.Equals(name, "PipelineVariable") || Names.Equals(name, "pv");

    private static bool IsPossiblePipelineVariableParameter(string name) =>
        IsPipelineVariableParameter(name) || "PipelineVariable".StartsWith(name, StringComparison.OrdinalIgnoreCase);

    private static CmdletInfo? ResolveCaptureBridge(CommandAst bridge, Func<string, Func<string, bool>, CommandInfo?> find,
        Func<string, bool> shadowed, bool storedList, bool terminal) =>
        bridge is { InvocationOperator: TokenKind.Unknown, Redirections.Count: 0 } &&
        bridge.GetCommandName() is { } command && find(command, shadowed) is CmdletInfo cmdlet &&
        (CalculatedPipelineCompletion.IsCaptureBridge(cmdlet.ImplementingType, bridge, storedList) ||
            storedList && terminal && bridge.CommandElements.Count == 1 && cmdlet.ImplementingType == typeof(OutNullCommand)) ? cmdlet : null;
}
