using System.Management.Automation;
using System.Management.Automation.Language;
using Microsoft.PowerShell.Commands;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.PowerShell;

internal static partial class SourceOutputCompletion
{
    private const string CsvImporterName = "Import-Csv";
    private const string CsvConverterName = "ConvertFrom-Csv";
    private static readonly StringComparison PathComparison = OperatingSystem.IsWindows()
        ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    internal sealed record WorkspaceCsvPath(string FullPath, string? RequiredDirectory, string? ScriptAnchor);
    internal sealed record CsvWorkspaceContext(Func<string?> ReadDirectory, Func<WorkspaceCsvPath, bool> CanUsePath);
    internal delegate IDefinitionDiskWitness StockProducerWitness(string name, Type expected, IReadOnlyList<VariablePath> receivers,
        WorkspaceCsvPath? path);

    private static bool IsCsvCommandName(string? name, string command) =>
        Names.Equals(name, command) || Names.Equals(name, "Microsoft.PowerShell.Utility\\" + command);

    private static Declaration? ReadCsvDeclaration(ScriptBlockAst script, Slot slot, CommandElementAst commandName,
        Token[] tokens, ParseError[] errors, WorkspaceCompletionRequest? workspace, Func<string, Func<string, bool>, CommandInfo?> findCommand,
        StockProducerWitness watchBinding, CsvWorkspaceContext context, CancellationToken token)
    {
        if (commandName is not StringConstantExpressionAst { StringConstantType: StringConstantType.BareWord } name ||
            name.Value != name.Extent.Text)
            return null;
        var import = IsCsvCommandName(name.Value, CsvImporterName);
        if (import ? workspace is null : !IsCsvCommandName(name.Value, CsvConverterName)) return null;
        var expected = import ? typeof(ImportCsvCommand) : typeof(ConvertFromCsvCommand);
        if (VerifiedStockPipeline(script, slot, name.Value, tokens, errors, findCommand, expected) is not { } pipeline ||
            ReadCsvInput(slot.Producer, pipeline, import) is not { } input)
            return null;

        WorkspaceCsvPath? dataPath = null;
        DiskSiblingSource.Snapshot? disk = null;
        string text;
        string label;
        if (import)
        {
            if (ReadCsvWorkspacePath(workspace!, input.Value, context, token) is not { } path ||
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
        var binding = watchBinding(name.Value, expected, slot.Variables, dataPath);
        var witness = dataPath is not null && disk is not null ? new CsvFileWitness(dataPath, disk.Version, binding) : binding;
        return new(new Shape.Record(output.Record, output.MaxRecords), label, new HashSet<string>(Names), witness);
    }

    private sealed record CsvInput(CommandElementAst Value, char Delimiter, IReadOnlyList<string>? Header);

    private static CsvInput? ReadCsvInput(CommandAst producer, PipelineAst pipeline, bool import)
    {
        CommandElementAst? value = !import && ReferenceEquals(LiteralDataPipelineProducer(pipeline), producer) &&
            pipeline.PipelineElements[0] is CommandExpressionAst { Expression: StringConstantExpressionAst piped } ? piped : null;
        char? delimiter = null;
        IReadOnlyList<string>? header = null;
        var encodingSpecified = false;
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
            if (value is null && (import ? Names.Equals(parameter.ParameterName, "LiteralPath") || Names.Equals(parameter.ParameterName, "Path")
                : Names.Equals(parameter.ParameterName, "InputObject")))
                value = expression;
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

        return value is null ? null : new(value, delimiter ?? ',', header);
    }

    private static IReadOnlyList<string>? ReadCsvHeader(ExpressionAst value) => value switch
    {
        StringConstantExpressionAst one => [one.Value],
        ArrayLiteralAst { Elements.Count: > 0 and <= 128 } array when array.Elements.All(item => item is StringConstantExpressionAst) =>
            array.Elements.Cast<StringConstantExpressionAst>().Select(item => item.Value).ToArray(),
        _ => null
    };

    private static WorkspaceCsvPath? ReadCsvWorkspacePath(WorkspaceCompletionRequest workspace, CommandElementAst value,
        CsvWorkspaceContext context, CancellationToken token)
    {
        if (DiskSiblingSource.NormalizeLocalPath(workspace.WorkspaceRoot) is not { } root ||
            context.ReadDirectory() is not { } currentDirectory)
            return null;
        string? target = null;
        string? scriptAnchor = null;
        string? requiredDirectory = null;
        if (value is ExpandableStringExpressionAst expandable && ReadCsvScriptRootSuffix(expandable) is { } suffix)
        {
            if (DiskSiblingSource.NormalizeLocalPath(workspace.Caller.SourcePath) is not { } caller ||
                !Path.GetExtension(caller).Equals(".ps1", StringComparison.OrdinalIgnoreCase) ||
                !WorkspaceModuleExports.IsInside(root, caller) || !DiskSiblingSource.IsOrdinaryFile(caller, token))
                return null;
            scriptAnchor = caller;
            target = Path.Combine(Path.GetDirectoryName(caller)!, suffix.Replace('/', Path.DirectorySeparatorChar));
        }
        else if (value is StringConstantExpressionAst literal && IsOrdinaryCsvSpelling(literal.Value))
        {
            if (Path.IsPathFullyQualified(literal.Value))
                target = literal.Value;
            else
            {
                // Only descendant paths; do not normalize away traversal through a provider drive or link.
                var relative = literal.Value.Replace('\\', '/');
                if (relative.StartsWith("./", StringComparison.Ordinal)) relative = relative[2..];
                if (!IsDescendantCsvPath(relative) ||
                    !(root.Equals(currentDirectory, PathComparison) || WorkspaceModuleExports.IsInside(root, currentDirectory)))
                    return null;
                target = Path.Combine(currentDirectory, relative.Replace('/', Path.DirectorySeparatorChar));
                requiredDirectory = currentDirectory;
            }
        }
        if (target is null || DiskSiblingSource.NormalizeLocalPath(target) is not { } fullPath ||
            !WorkspaceModuleExports.IsInside(root, fullPath))
            return null;
        var extension = Path.GetExtension(fullPath);
        if (!Names.Equals(extension, ".csv") && !Names.Equals(extension, ".tsv")) return null;

        var result = new WorkspaceCsvPath(fullPath, requiredDirectory, scriptAnchor);
        return context.CanUsePath(result) ? result : null;
    }

    private static bool IsOrdinaryCsvSpelling(string path) =>
        path.Length is > 0 and <= 4096 && !path.StartsWith('~') && path.AsSpan().IndexOfAny("*?[]`") < 0 &&
        !path.Any(char.IsControl) && (OperatingSystem.IsWindows()
            ? path.IndexOf(':') is -1 or 1 && path.LastIndexOf(':') == path.IndexOf(':')
            : !path.Contains('\\') && !path.Contains(':'));

    private static bool IsDescendantCsvPath(string path) => IsOrdinaryCsvSpelling(path) && !path.Contains(':') &&
        path.Split('/').All(part => part is not ("" or "." or ".."));

    private static string? ReadCsvScriptRootSuffix(ExpandableStringExpressionAst expression)
    {
        if (expression is not { StringConstantType: StringConstantType.DoubleQuoted,
            NestedExpressions: [VariableExpressionAst { VariablePath.IsUnqualified: true } variable] } ||
            !Names.Equals(variable.VariablePath.UserPath, "PSScriptRoot") ||
            variable.Extent.StartOffset != expression.Extent.StartOffset + 1 ||
            !(Names.Equals(variable.Extent.Text, "$PSScriptRoot") || Names.Equals(variable.Extent.Text, "${PSScriptRoot}")))
            return null;
        var text = expression.Extent.Text;
        var offset = variable.Extent.EndOffset - expression.Extent.StartOffset;
        if (text[0] != '"' || text[^1] != '"' || offset >= text.Length - 1 || text[offset] != '/')
            return null;
        var suffix = text[(offset + 1)..^1];
        return suffix.AsSpan().IndexOfAny("`$\"\\") < 0 && IsDescendantCsvPath(suffix) ? suffix : null;
    }

    private sealed record CsvFileWitness(WorkspaceCsvPath Data, DiskSiblingSource.Stamp Version, IDefinitionDiskWitness Binding)
        : IDefinitionDiskWitness
    {
        public async Task<bool> IsCurrentAsync(CancellationToken token) =>
            await Binding.IsCurrentAsync(token).ConfigureAwait(false) && await Task.Run(() =>
                (Data.ScriptAnchor is null || DiskSiblingSource.IsOrdinaryFile(Data.ScriptAnchor, token)) &&
                DiskSiblingSource.IsCurrent(Data.FullPath, Version, token), token).ConfigureAwait(false);
    }
}
