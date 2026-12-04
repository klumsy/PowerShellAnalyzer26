using System.Management.Automation;
using System.Management.Automation.Language;
using Microsoft.PowerShell.Commands;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.PowerShell;

internal static partial class SourceOutputCompletion
{
    private const string CsvImporterName = "Import-Csv";
    private const string CsvConverterName = "ConvertFrom-Csv";

    private static bool IsCsvCommandName(string? name, string command) =>
        Names.Equals(name, command) || Names.Equals(name, "Microsoft.PowerShell.Utility\\" + command);

    private static Declaration? ReadCsvDeclaration(ScriptBlockAst script, Slot slot, CommandElementAst commandName,
        Token[] tokens, ParseError[] errors, WorkspaceCompletionRequest? workspace, Func<string, Func<string, bool>, CommandInfo?> findCommand,
        StockProducerWitness watchBinding, DataWorkspaceContext context, CancellationToken token)
    {
        if (slot.Producer is not { Parent: PipelineAst pipeline } producer ||
            commandName is not StringConstantExpressionAst { StringConstantType: StringConstantType.BareWord } name ||
            name.Value != name.Extent.Text)
            return null;
        var import = IsCsvCommandName(name.Value, CsvImporterName);
        if (import ? workspace is null : !IsCsvCommandName(name.Value, CsvConverterName)) return null;
        var expected = import ? typeof(ImportCsvCommand) : typeof(ConvertFromCsvCommand);
        if (ReadCsvInput(producer, pipeline, import,
                slot.Capture is { StoredList: true } ? slot.CaptureOptionFor(producer) : null) is not { } input)
            return null;
        var operand = import ? ReadDataPathOperand(script, input.Value) : null;
        if (import && operand is null ||
            VerifiedStockPipeline(script, slot, name.Value, tokens, errors, findCommand, expected, operand?.Assignment) is null) return null;

        WorkspaceDataPath? dataPath = null;
        DiskSiblingSource.Snapshot? disk = null;
        string text;
        string label;
        if (import)
        {
            if (ReadWorkspaceDataPath(script, workspace!, operand!, findCommand, context, token, input.LiteralPath, ".csv", ".tsv") is not { } path ||
                DiskSiblingSource.Read(path.FullPath, token, allowBomUnicode: true) is not { } snapshot)
                return null;
            dataPath = path;
            disk = snapshot;
            text = snapshot.Text;
            label = $"CSV {Path.GetRelativePath(workspace!.WorkspaceRoot, path.FullPath)}";
        }
        else
        {
            if (input.Value is not StringConstantExpressionAst literal || !IsQuotedDataLiteral(literal)) return null;
            text = literal.Value;
            label = "literal ConvertFrom-Csv";
        }

        if (SourceRecordOutput.ReadCsv(text, input.Delimiter, input.Header, token) is not { } output) return null;
        var witness = dataPath is not null && disk is not null
            ? WatchDataRead(dataPath, disk.Version, watchBinding, slot.Variables, [new(name.Value, expected)])
            : watchBinding([new(name.Value, expected)], slot.Variables, null);
        return new(new Shape.Record(output.Record, output.MaxRecords), label, new HashSet<string>(Names), witness);
    }

    private sealed record CsvInput(CommandElementAst Value, char Delimiter, IReadOnlyList<string>? Header, bool LiteralPath);

    private static CsvInput? ReadCsvInput(CommandAst producer, PipelineAst pipeline, bool import, CommandParameterAst? capture)
    {
        CommandElementAst? value = !import && ReferenceEquals(LiteralDataPipelineProducer(pipeline), producer) &&
            pipeline.PipelineElements[0] is CommandExpressionAst { Expression: StringConstantExpressionAst piped } ? piped : null;
        char? delimiter = null;
        IReadOnlyList<string>? header = null;
        var encodingSpecified = false;
        var literalPath = false;
        for (var index = 1; index < producer.CommandElements.Count; index++)
        {
            if (producer.CommandElements[index] is not CommandParameterAst parameter)
            {
                if (value is not null || producer.CommandElements[index] is not ExpressionAst positional) return null;
                value = positional;
                continue;
            }

            var argument = parameter.Argument ?? (++index < producer.CommandElements.Count ? producer.CommandElements[index] : null);
            if (argument is not ExpressionAst expression) return null;
            if (ReferenceEquals(parameter, capture))
            {
                if (ReadCaptureVariableName(expression) is null) return null;
                continue;
            }
            if (value is null && (import ? Names.Equals(parameter.ParameterName, "LiteralPath") || Names.Equals(parameter.ParameterName, "Path")
                : Names.Equals(parameter.ParameterName, "InputObject")))
            {
                value = expression;
                literalPath = import && Names.Equals(parameter.ParameterName, "LiteralPath");
            }
            else if (delimiter is null && Names.Equals(parameter.ParameterName, "Delimiter") &&
                expression is StringConstantExpressionAst { Value: { Length: 1 } separator } &&
                (separator[0] == '\t' || !char.IsControl(separator[0]) && separator[0] is not '"' and not '#'))
                delimiter = separator[0];
            else if (header is null && Names.Equals(parameter.ParameterName, "Header") && ReadCsvHeader(expression) is { } names)
                header = names;
            else if (import && !encodingSpecified && Names.Equals(parameter.ParameterName, "Encoding") &&
                expression is StringConstantExpressionAst encoding &&
                (Names.Equals(encoding.Value, "utf8") || Names.Equals(encoding.Value, "utf8NoBOM") || Names.Equals(encoding.Value, "utf8BOM")))
                encodingSpecified = true;
            else
                return null;
        }

        return value is null ? null : new(value, delimiter ?? ',', header, literalPath);
    }

    private static IReadOnlyList<string>? ReadCsvHeader(ExpressionAst value) => value switch
    {
        StringConstantExpressionAst one => [one.Value],
        ArrayLiteralAst { Elements.Count: > 0 and <= 128 } array when array.Elements.All(item => item is StringConstantExpressionAst) =>
            array.Elements.Cast<StringConstantExpressionAst>().Select(item => item.Value).ToArray(),
        _ => null
    };
}
