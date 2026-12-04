using System.Management.Automation;
using System.Management.Automation.Language;
using Microsoft.PowerShell.Commands;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.PowerShell;

internal static partial class SourceOutputCompletion
{
    private const string StringDataConverterName = "ConvertFrom-StringData";

    private static bool IsStringDataConverterName(string? name) => IsStockName(name, "Utility", StringDataConverterName);

    private static Declaration? ReadStringDataDeclaration(ScriptBlockAst script, Slot slot, Token[] tokens, ParseError[] errors,
        WorkspaceCompletionRequest? workspace, Func<string, Func<string, bool>, CommandInfo?> findCommand,
        StockProducerWitness watchBinding, DataWorkspaceContext context, CancellationToken token)
    {
        if (slot.Producer is not { Parent: PipelineAst pipeline } converter ||
            !HasExactCommandSpelling(converter, out var name) || !IsStringDataConverterName(name))
            return null;

        var literalPipe = ReferenceEquals(LiteralDataPipelineProducer(pipeline), converter);
        var filePipe = ReferenceEquals(WorkspaceTextPipelineProducer(pipeline), converter);
        if (!literalPipe && !filePipe && !ReferenceEquals(pipeline.PipelineElements[0], converter) ||
            ReadStringDataArguments(converter, literalPipe || filePipe,
                slot.Capture is { StoredList: true } ? slot.CaptureOptionFor(converter) : null) is not { } arguments)
            return null;

        var value = literalPipe ? ((CommandExpressionAst)pipeline.PipelineElements[0]).Expression : arguments.Value;
        var converterBinding = new StockOutputBinding(name, typeof(ConvertFromStringDataCommand));
        string input, origin;
        IDefinitionDiskWitness witness;
        if (value is StringConstantExpressionAst literal && IsQuotedDataLiteral(literal))
        {
            if (VerifiedStockPipeline(script, slot, name, tokens, errors, findCommand, converterBinding.ImplementingType) is null) return null;
            input = literal.Value;
            origin = "StringData literal";
            witness = watchBinding([converterBinding], slot.Variables, null);
        }
        else
        {
            var loader = filePipe ? pipeline.PipelineElements[0] as CommandAst :
                value is ParenExpressionAst { Pipeline: PipelineAst { Background: false, PipelineElements: [CommandAst command] } }
                    ? command : null;
            if (workspace is null || loader is null || !HasExactCommandSpelling(loader, out var loaderName) ||
                !IsStockName(loaderName, "Management", GetContentName) ||
                findCommand(loaderName, candidate => HasSourceFunction(script, candidate)) is not CmdletInfo content ||
                content.ImplementingType != typeof(GetContentCommand) ||
                ReadPathArgument(loader, requireRaw: true) is not { } pathArgument ||
                ReadDataPathOperand(script, pathArgument.Path) is not { } operand ||
                VerifiedStockPipeline(script, slot, name, tokens, errors, findCommand, converterBinding.ImplementingType, operand.Assignment) is null ||
                ReadWorkspaceDataPath(script, workspace, operand, findCommand, context, token, pathArgument.Literal,
                    ".txt", ".strings", ".properties") is not { } path ||
                DiskSiblingSource.Read(path.FullPath, token, allowBomUnicode: true) is not { } file)
                return null;

            input = file.Text;
            origin = $"StringData {Path.GetRelativePath(workspace.WorkspaceRoot, path.FullPath)}";
            witness = WatchDataRead(path, file.Version, watchBinding, slot.Variables,
                [new(loaderName, typeof(GetContentCommand)), converterBinding]);
        }

        if (SourceRecordOutput.ReadStringData(input, arguments.Delimiter, token) is not { } output) return null;
        return new(new Shape.Record(output.Record, output.MaxRecords) { ExactRows = output.ExactRows },
            origin, new HashSet<string>(Names), witness);
    }

    private readonly record struct StringDataArguments(ExpressionAst? Value, char Delimiter);

    private static StringDataArguments? ReadStringDataArguments(CommandAst converter, bool piped, CommandParameterAst? capture)
    {
        ExpressionAst? value = null;
        char? delimiter = null;
        for (var index = 1; index < converter.CommandElements.Count; index++)
        {
            if (converter.CommandElements[index] is not CommandParameterAst parameter)
            {
                if (piped || converter.CommandElements[index] is not ExpressionAst positional) return null;
                if (value is null) value = positional;
                else if (delimiter is null && ReadDelimiter(positional) is { } separator) delimiter = separator;
                else return null;
                continue;
            }

            var argument = parameter.Argument ?? (++index < converter.CommandElements.Count ? converter.CommandElements[index] : null);
            if (argument is not ExpressionAst expression) return null;
            if (ReferenceEquals(parameter, capture))
            {
                if (ReadCaptureVariableName(expression) is null) return null;
            }
            else if (!piped && value is null && Names.Equals(parameter.ParameterName, "StringData"))
                value = expression;
            else if (delimiter is null && Names.Equals(parameter.ParameterName, "Delimiter") && ReadDelimiter(expression) is { } separator)
                delimiter = separator;
            else return null;
        }
        return piped || value is not null ? new(value, delimiter ?? '=') : null;

        static char? ReadDelimiter(ExpressionAst expression) =>
            expression is StringConstantExpressionAst { Value: { Length: 1 } text } &&
            (text[0] == '\t' || !char.IsControl(text[0])) ? text[0] : null;
    }
}
