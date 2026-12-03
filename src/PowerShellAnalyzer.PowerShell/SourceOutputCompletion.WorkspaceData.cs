using System.Management.Automation;
using System.Management.Automation.Language;
using Microsoft.PowerShell.Commands;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.PowerShell;

internal static partial class SourceOutputCompletion
{
    private const string DataFileImporterName = "Import-PowerShellDataFile";
    private const string GetContentName = "Get-Content";
    private static readonly StringComparison PathComparison = OperatingSystem.IsWindows()
        ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    internal sealed record WorkspaceDataPath(string FullPath, string? RequiredDirectory, string? ScriptAnchor);
    internal sealed record DataWorkspaceContext(Func<string?> ReadDirectory, Func<WorkspaceDataPath, bool> CanUsePath);
    internal sealed record StockOutputBinding(string Name, Type ImplementingType);
    internal delegate IDefinitionDiskWitness StockProducerWitness(IReadOnlyList<StockOutputBinding> commands, IReadOnlyList<VariablePath> receivers,
        WorkspaceDataPath? path);

    private static bool IsStockName(string? name, string module, string command) =>
        Names.Equals(name, command) || Names.Equals(name, $"Microsoft.PowerShell.{module}\\{command}");

    internal static bool MightReadWorkspaceData(string source) =>
        source.Contains(CsvImporterName, StringComparison.OrdinalIgnoreCase) || MightReadWorkspaceConfiguration(source) ||
        DraftObjectMemberCompletion.MightContainXml(source) && source.Contains(GetContentName, StringComparison.OrdinalIgnoreCase);

    internal static (string Text, string Origin, IDefinitionDiskWitness Witness)? ReadWorkspaceXml(
        ScriptBlockAst script, ExpressionAst source, WorkspaceCompletionRequest workspace, IReadOnlyList<VariablePath> receivers,
        Func<string, Func<string, bool>, CommandInfo?> findCommand, StockProducerWitness watchBinding, DataWorkspaceContext context,
        CancellationToken token)
    {
        if (source is not ParenExpressionAst { Pipeline: PipelineAst { Background: false, PipelineElements: [CommandAst loader] } } ||
            !HasExactCommandSpelling(loader, out var name) || !IsStockName(name, "Management", GetContentName) ||
            findCommand(name, candidate => HasSourceFunction(script, candidate)) is not CmdletInfo cmdlet ||
            cmdlet.ImplementingType != typeof(GetContentCommand) || ReadPathArgument(loader, requireRaw: true) is not { } input ||
            ReadWorkspaceDataPath(workspace, input.Path, context, token, input.Literal, ".xml") is not { } data ||
            DiskSiblingSource.Read(data.FullPath, token, allowBomUnicode: true) is not { } file)
            return null;

        return (file.Text, Path.GetRelativePath(workspace.WorkspaceRoot, data.FullPath),
            new DataFileWitness(data, file.Version, watchBinding([new(name, typeof(GetContentCommand))], receivers, data)));
    }

    private static bool MightReadWorkspaceConfiguration(string source) =>
        source.Contains(DataFileImporterName, StringComparison.OrdinalIgnoreCase) ||
        source.Contains(JsonConverterName, StringComparison.OrdinalIgnoreCase) && source.Contains(GetContentName, StringComparison.OrdinalIgnoreCase);

    private static bool HasExactCommandSpelling(CommandAst command, out string name)
    {
        name = command.GetCommandName() ?? string.Empty;
        return command is { InvocationOperator: TokenKind.Unknown, Redirections.Count: 0,
            CommandElements: [StringConstantExpressionAst { StringConstantType: StringConstantType.BareWord } spelling, ..] } &&
            name == spelling.Extent.Text;
    }

    private static CommandAst? WorkspaceJsonPipelineProducer(PipelineAst pipeline) =>
        pipeline.PipelineElements is [CommandAst loader, CommandAst converter, ..] &&
        IsStockName(loader.GetCommandName(), "Management", GetContentName) && IsJsonConverterName(converter.GetCommandName())
            ? converter : null;

    private static Declaration? ReadWorkspaceDataDeclaration(ScriptBlockAst script, Slot slot, Token[] tokens, ParseError[] errors,
        WorkspaceCompletionRequest workspace, Func<string, Func<string, bool>, CommandInfo?> findCommand,
        StockProducerWitness watchBinding, DataWorkspaceContext context, CancellationToken token)
    {
        if (slot.Producer is not { Parent: PipelineAst pipeline } producer ||
            !HasExactCommandSpelling(producer, out var producerName))
            return null;

        var json = IsJsonConverterName(producerName);
        var producerType = json ? typeof(ConvertFromJsonCommand) : typeof(ImportPowerShellDataFileCommand);
        if (!json && !IsStockName(producerName, "Utility", DataFileImporterName) ||
            VerifiedStockPipeline(script, slot, producerName, tokens, errors, findCommand, producerType) is null)
            return null;

        var loader = producer;
        var loaderName = producerName;
        var asHashtable = false;
        var capture = slot.Capture is { StoredList: true } ? slot.CaptureOptionFor(producer) : null;
        if (json)
        {
            if (ReadJsonFileLoader(pipeline, producer, capture) is not { } jsonInput ||
                !HasExactCommandSpelling(jsonInput.Loader, out loaderName) || !IsStockName(loaderName, "Management", GetContentName) ||
                findCommand(loaderName, candidate => HasSourceFunction(script, candidate)) is not CmdletInfo { ImplementingType: var type } ||
                type != typeof(GetContentCommand))
                return null;
            (loader, asHashtable) = jsonInput;
        }
        else if (!ReferenceEquals(pipeline.PipelineElements[0], loader)) return null;

        if (ReadPathArgument(loader, requireRaw: json, capture: json ? null : capture) is not { } input ||
            ReadWorkspaceDataPath(workspace, input.Path, context, token, input.Literal, json ? ".json" : ".psd1") is not { } data ||
            DiskSiblingSource.Read(data.FullPath, token, allowBomUnicode: true) is not { } file ||
            (json ? SourceRecordOutput.ReadJson(file.Text, asHashtable, token) : SourceRecordOutput.ReadPowerShellDataFile(file.Text, token)) is not { } output)
            return null;

        var binding = watchBinding(json ? [new(loaderName, typeof(GetContentCommand)), new(producerName, producerType)] :
            [new(producerName, producerType)], slot.Variables, data);
        var label = $"{(json ? "JSON" : "PowerShell data")} {Path.GetRelativePath(workspace.WorkspaceRoot, data.FullPath)}";
        return new(new Shape.Record(output.Record, output.MaxRecords) { ExactRows = output.ExactRows }, label, new HashSet<string>(Names),
            new DataFileWitness(data, file.Version, binding));
    }

    private static (CommandAst Loader, bool AsHashtable)? ReadJsonFileLoader(PipelineAst pipeline, CommandAst converter,
        CommandParameterAst? capture)
    {
        var loader = ReferenceEquals(WorkspaceJsonPipelineProducer(pipeline), converter) ? pipeline.PipelineElements[0] as CommandAst : null;
        if (loader is null && !ReferenceEquals(pipeline.PipelineElements[0], converter)) return null;

        var asHashtable = false;
        for (var index = 1; index < converter.CommandElements.Count; index++)
        {
            CommandElementAst? argument = converter.CommandElements[index];
            if (capture is not null && ReferenceEquals(argument, capture))
            {
                if (ReadCaptureVariableName(capture.Argument ?? (++index < converter.CommandElements.Count
                    ? converter.CommandElements[index] as ExpressionAst : null)) is null) return null;
                continue;
            }
            if (argument is CommandParameterAst { Argument: null } flag && Names.Equals(flag.ParameterName, "AsHashtable") && !asHashtable)
            {
                asHashtable = true;
                continue;
            }
            if (loader is not null) return null;
            if (argument is CommandParameterAst input && Names.Equals(input.ParameterName, "InputObject"))
                argument = input.Argument ?? (++index < converter.CommandElements.Count ? converter.CommandElements[index] : null);
            if (argument is not ParenExpressionAst { Pipeline: PipelineAst { Background: false, PipelineElements: [CommandAst content] } })
                return null;
            loader = content;
        }
        return loader is null ? null : (loader, asHashtable);
    }

    private static (ExpressionAst Path, bool Literal)? ReadPathArgument(CommandAst command, bool requireRaw,
        CommandParameterAst? capture = null)
    {
        ExpressionAst? path = null;
        var literal = false;
        var raw = false;
        for (var index = 1; index < command.CommandElements.Count; index++)
        {
            if (command.CommandElements[index] is CommandParameterAst flag)
            {
                if (ReferenceEquals(flag, capture))
                {
                    if (ReadCaptureVariableName(flag.Argument ?? (++index < command.CommandElements.Count
                        ? command.CommandElements[index] as ExpressionAst : null)) is null) return null;
                    continue;
                }
                if (requireRaw && !raw && flag.Argument is null && Names.Equals(flag.ParameterName, "Raw"))
                    raw = true;
                else if (path is null && (Names.Equals(flag.ParameterName, "LiteralPath") || Names.Equals(flag.ParameterName, "Path")) &&
                    (flag.Argument ?? (++index < command.CommandElements.Count ? command.CommandElements[index] : null)) is ExpressionAst value)
                {
                    path = value;
                    literal = Names.Equals(flag.ParameterName, "LiteralPath");
                }
                else return null;
            }
            else if (path is null && command.CommandElements[index] is ExpressionAst positional)
                path = positional;
            else return null;
        }
        return path is not null && raw == requireRaw ? (path, literal) : null;
    }

    private static WorkspaceDataPath? ReadWorkspaceDataPath(WorkspaceCompletionRequest workspace, CommandElementAst value,
        DataWorkspaceContext context, CancellationToken token, bool literalPath, params string[] extensions)
    {
        if (DiskSiblingSource.NormalizeLocalPath(workspace.WorkspaceRoot) is not { } root ||
            context.ReadDirectory() is not { } currentDirectory)
            return null;
        string? target = null;
        string? scriptAnchor = null;
        string? requiredDirectory = null;
        if (value is ExpandableStringExpressionAst expandable && ReadDataScriptRootSuffix(expandable, literalPath) is { } suffix)
        {
            if (DiskSiblingSource.NormalizeLocalPath(workspace.Caller.SourcePath) is not { } caller ||
                !Path.GetExtension(caller).Equals(".ps1", StringComparison.OrdinalIgnoreCase) ||
                !WorkspaceModuleExports.IsInside(root, caller) || !DiskSiblingSource.IsOrdinaryFile(caller, token))
                return null;
            scriptAnchor = caller;
            target = Path.Combine(Path.GetDirectoryName(caller)!, suffix.Replace('/', Path.DirectorySeparatorChar));
        }
        else if (value is StringConstantExpressionAst literal && IsOrdinaryDataSpelling(literal.Value, literalPath))
        {
            if (Path.IsPathFullyQualified(literal.Value))
                target = literal.Value;
            else
            {
                var relative = literal.Value.Replace('\\', '/');
                if (relative.StartsWith("./", StringComparison.Ordinal)) relative = relative[2..];
                if (!IsDescendantDataPath(relative, literalPath) ||
                    !(root.Equals(currentDirectory, PathComparison) || WorkspaceModuleExports.IsInside(root, currentDirectory)))
                    return null;
                target = Path.Combine(currentDirectory, relative.Replace('/', Path.DirectorySeparatorChar));
                requiredDirectory = currentDirectory;
            }
        }
        if (target is null || DiskSiblingSource.NormalizeLocalPath(target) is not { } fullPath ||
            !WorkspaceModuleExports.IsInside(root, fullPath) ||
            !literalPath && fullPath.AsSpan().IndexOfAny("[]`*?") >= 0 ||
            !extensions.Contains(Path.GetExtension(fullPath), Names))
            return null;

        var result = new WorkspaceDataPath(fullPath, requiredDirectory, scriptAnchor);
        return context.CanUsePath(result) ? result : null;
    }

    private static bool IsOrdinaryDataSpelling(string path, bool literalPath) =>
        path.Length is > 0 and <= 4096 && !path.StartsWith('~') && path.AsSpan().IndexOfAny(literalPath ? "*?`" : "*?[]`") < 0 &&
        !path.Any(char.IsControl) && (OperatingSystem.IsWindows()
            ? path.IndexOf(':') is -1 or 1 && path.LastIndexOf(':') == path.IndexOf(':')
            : !path.Contains('\\') && !path.Contains(':'));

    private static bool IsDescendantDataPath(string path, bool literalPath) => IsOrdinaryDataSpelling(path, literalPath) && !path.Contains(':') &&
        path.Split('/').All(part => part is not ("" or "." or ".."));

    private static string? ReadDataScriptRootSuffix(ExpandableStringExpressionAst expression, bool literalPath)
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
        return suffix.AsSpan().IndexOfAny("`$\"\\") < 0 && IsDescendantDataPath(suffix, literalPath) ? suffix : null;
    }

    private sealed record DataFileWitness(WorkspaceDataPath Data, DiskSiblingSource.Stamp Version, IDefinitionDiskWitness Binding)
        : IDefinitionDiskWitness
    {
        public async Task<bool> IsCurrentAsync(CancellationToken token) =>
            await Binding.IsCurrentAsync(token).ConfigureAwait(false) && await Task.Run(() =>
                (Data.ScriptAnchor is null || DiskSiblingSource.IsOrdinaryFile(Data.ScriptAnchor, token)) &&
                DiskSiblingSource.IsCurrent(Data.FullPath, Version, token), token).ConfigureAwait(false);
    }
}
