using System.Management.Automation;
using System.Management.Automation.Language;
using Microsoft.PowerShell.Commands;

namespace PowerShellAnalyzer.PowerShell;

internal static partial class SourceOutputCompletion
{
    private const string JsonConverterName = "ConvertFrom-Json";
    private const string QualifiedJsonConverterName = "Microsoft.PowerShell.Utility\\ConvertFrom-Json";

    private static bool IsJsonConverterName(string? name) =>
        Names.Equals(name, JsonConverterName) || Names.Equals(name, QualifiedJsonConverterName);

    private static Declaration? ReadLiteralJsonDeclaration(ScriptBlockAst script, Slot slot, CommandElementAst commandName,
        Token[] tokens, ParseError[] errors, Func<string, Func<string, bool>, CommandInfo?> findCommand,
        StockProducerWitness watchBinding, CancellationToken token)
    {
        if (slot.Producer is not { } producer ||
            commandName is not StringConstantExpressionAst { StringConstantType: StringConstantType.BareWord } name ||
            name.Value != name.Extent.Text || !IsJsonConverterName(name.Value) ||
            VerifiedStockPipeline(script, slot, name.Value, tokens, errors, findCommand, typeof(ConvertFromJsonCommand)) is not { } pipeline ||
            !ReferenceEquals(pipeline.PipelineElements[0], producer) && !ReferenceEquals(LiteralDataPipelineProducer(pipeline), producer) ||
            ReadJsonArgument(producer, pipeline, slot.CaptureOptionFor(producer)) is not { } argument ||
            SourceRecordOutput.ReadJson(argument.Text, argument.AsHashtable, token) is not { } output)
            return null;

        return new(new Shape.Record(output.Record, output.MaxRecords) { ExactRows = output.ExactRows }, "literal ConvertFrom-Json",
            new HashSet<string>(Names), watchBinding([new(name.Value, typeof(ConvertFromJsonCommand))], slot.Variables, null));
    }

    private static (string Text, bool AsHashtable)? ReadJsonArgument(CommandAst converter, PipelineAst pipeline, CommandParameterAst? capture)
    {
        var fromPipeline = ReferenceEquals(LiteralDataPipelineProducer(pipeline), converter);
        var literal = fromPipeline && pipeline.PipelineElements[0] is CommandExpressionAst { Expression: StringConstantExpressionAst piped }
            ? piped : null;
        var asHashtable = false;
        for (var index = 1; index < converter.CommandElements.Count; index++)
        {
            switch (converter.CommandElements[index])
            {
                case CommandParameterAst option when ReferenceEquals(option, capture):
                    if (ReadCaptureVariableName(option.Argument ?? (++index < converter.CommandElements.Count
                        ? converter.CommandElements[index] as ExpressionAst : null)) is null) return null;
                    break;
                case CommandParameterAst { Argument: null } flag when Names.Equals(flag.ParameterName, "AsHashtable") && !asHashtable:
                    asHashtable = true;
                    break;
                case CommandParameterAst input when Names.Equals(input.ParameterName, "InputObject") && literal is null:
                    if ((input.Argument ?? (++index < converter.CommandElements.Count ? converter.CommandElements[index] : null))
                        is not StringConstantExpressionAst named || !IsQuotedDataLiteral(named))
                        return null;
                    literal = named;
                    break;
                case StringConstantExpressionAst value when literal is null && IsQuotedDataLiteral(value):
                    literal = value;
                    break;
                default:
                    return null;
            }
        }
        return literal is null ? null : (literal.Value, asHashtable);
    }
}
