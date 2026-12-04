using System.Management.Automation;
using System.Management.Automation.Language;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.PowerShell;

internal sealed partial class WorkspaceModuleExports
{
    internal static bool ReadLiteralRenameMetadata(string workspace, string modulePath, string sourcePath,
        string source, bool inModuleScope, string previous, string proposed, IReadOnlySet<int> listOffsets,
        List<StringConstantExpressionAst> edits)
    {
        if (IsLoaderBinding(proposed)) return false;
        if (inModuleScope)
        {
            if (ParseScript(source, out _, out _) is not { EndBlock.Statements: { } statements } script) return false;
            if (listOffsets.Count > 0)
            {
                edits.AddRange(script.FindAll(node => node is StringConstantExpressionAst literal &&
                    listOffsets.Contains(literal.Extent.StartOffset) && Names.Equals(literal.Value, previous), false)
                    .Cast<StringConstantExpressionAst>());
                if (edits.Count != listOffsets.Count) return false;
            }
            foreach (var statement in statements)
            {
                // The owning import has already verified the module's initialization and loaders.
                if (GetDirectCommand(statement) is not { InvocationOperator: TokenKind.Unknown } command) continue;
                if (IsCommand(command, "Set-Alias") || IsCommand(command, "New-Alias"))
                {
                    if (command.CommandElements is not [_, StringConstantExpressionAst name, StringConstantExpressionAst target] ||
                        !IsBare(name.Value) || !IsBare(target.Value) || Names.Equals(name.Value, proposed) ||
                        Names.Equals(target.Value, proposed))
                        return false;
                    if (Names.Equals(target.Value, previous)) edits.Add(target);
                }
                else if (IsCommand(command, "Export-ModuleMember"))
                {
                    if (!ReadExportCommand(command, [], [], (_, _) => [])) return false;
                    for (var index = 1; index < command.CommandElements.Count; index += 2)
                        if (command.CommandElements[index] is CommandParameterAst flag && Names.Equals(flag.ParameterName, "Function") &&
                            command.CommandElements[index + 1] is ExpressionAst value && ReadPatterns(value) is not null &&
                            !ReadFunctionPatterns(value)) return false;
                }
            }
            return true;
        }

        if (!Path.GetExtension(sourcePath).Equals(".psd1", StringComparison.OrdinalIgnoreCase)) return true;
        var directory = Path.GetDirectoryName(sourcePath)!;
        if (ParseScript(source, out _, out _) is not { EndBlock.Statements: [var only] } || GetExpression(only) is not HashtableAst table)
            return !MayNameModule(source);
        var rootModule = Values("RootModule", "ModuleToProcess").ToArray();
        var matches = rootModule.OfType<StringConstantExpressionAst>().Any(value =>
            Paths.Equals(ResolvePath(workspace, directory, value.Value, scriptModuleOnly: true), modulePath));
        if (!matches)
        {
            // A secondary manifest can re-export the module through a nested manifest or a named requirement.
            // Static rename does not attempt to rewrite or validate that graph.
            var dependencies = Values("NestedModules", "RequiredModules").ToArray();
            return !dependencies.Any(value => MayNameModule(value?.Extent.Text ?? source) ||
                    source.Contains(previous, StringComparison.OrdinalIgnoreCase) &&
                    (value is null || ReadRequirements(value) is not { Length: 0 })) &&
                (!MayNameModule(source) || rootModule is [] || rootModule is [StringConstantExpressionAst literal] &&
                    !Names.Equals(Path.GetFileName(literal.Value.Replace('\\', '/')), Path.GetFileName(modulePath)));
        }
        if (ReadManifest(source) is not { Nested.Length: 0, Required.Length: 0 }) return false;
        return Values("FunctionsToExport").All(value => value is not null && ReadFunctionPatterns(value));

        IEnumerable<ExpressionAst?> Values(params string[] names) => table.KeyValuePairs.Where(pair =>
            pair.Item1 is StringConstantExpressionAst name && names.Contains(name.Value, Names)).Select(pair => GetExpression(pair.Item2));

        bool MayNameModule(string text) => text.Contains(Path.GetFileNameWithoutExtension(modulePath), StringComparison.OrdinalIgnoreCase) ||
            text.Contains(previous, StringComparison.OrdinalIgnoreCase);

        bool ReadFunctionPatterns(ExpressionAst expression)
        {
            if (ReadPatterns(expression) is null) return false;
            foreach (var literal in expression.FindAll(node => node is StringConstantExpressionAst, false).Cast<StringConstantExpressionAst>())
            {
                if (Names.Equals(literal.Value, previous)) edits.Add(literal);
                else if (Matches(previous, [literal.Value]) != Matches(proposed, [literal.Value])) return false;
            }
            return true;
        }
    }

    internal static string? PlanLiteralFunctionListRename(WorkspaceModuleRenameScope scope, string previous, string proposed,
        Dictionary<string, HashSet<int>> offsets, CancellationToken token)
    {
        var variables = new HashSet<string>(Names);
        foreach (var list in scope.FunctionLists)
        {
            token.ThrowIfCancellationRequested();
            foreach (var literal in list.Literals)
            {
                if (Names.Equals(literal.Value, previous))
                {
                    if (!offsets.TryGetValue(literal.Path, out var file)) offsets.Add(literal.Path, file = []);
                    file.Add(literal.Offset);
                    variables.UnionWith(list.Variables.Select(site => site.Name));
                }
                else if (Matches(previous, [literal.Value]) != Matches(proposed, [literal.Value]))
                    return "Cannot safely rename a changing module export pattern.";
            }
        }
        if (variables.Count == 0) return null;

        // Only reads and writes that feed a proven function export can observe the rewritten values.
        var uses = scope.FunctionLists.SelectMany(list => list.Variables).ToLookup(site => site.Path, Paths);
        foreach (var source in scope.Sources)
        {
            token.ThrowIfCancellationRequested();
            var allowedOffsets = uses[source.SourcePath].Select(site => site.Offset).ToHashSet();
            if (ParseScript(source.Text, out _, out _) is not { } script || script.Find(HasOtherUse, true) is not null)
                return $"The module export list may also be used outside function exports in {Path.GetFileName(source.SourcePath)}. Nothing was renamed.";

            bool HasOtherUse(Ast node)
            {
                token.ThrowIfCancellationRequested();
                return node switch
                {
                    VariableExpressionAst variable => HasOtherVariableUse(variable),
                    StringConstantExpressionAst text => text.Value.Contains("variable:", StringComparison.OrdinalIgnoreCase),
                    ExpandableStringExpressionAst text => text.Value.Contains("variable:", StringComparison.OrdinalIgnoreCase),
                    CommandAst command => command.GetCommandName() is { } name &&
                        VariableAccessCommands.Contains(name[(name.LastIndexOf('\\') + 1)..]),
                    _ => false
                };
            }

            bool HasOtherVariableUse(VariableExpressionAst variable)
            {
                var path = variable.VariablePath.UserPath;
                var name = path[(path.LastIndexOf(':') + 1)..];
                return Names.Equals(name, "ExecutionContext") || Names.Equals(name, "PSCmdlet") ||
                    variables.Contains(name) && !allowedOffsets.Contains(variable.Extent.StartOffset);
            }
        }
        return null;
    }

    private static readonly HashSet<string> VariableAccessCommands = new([
        "Get-Variable", "New-Variable", "Set-Variable", "Clear-Variable", "Remove-Variable", "gv", "nv", "sv", "clv", "rv",
        "Invoke-Expression", "iex"
    ], StringComparer.OrdinalIgnoreCase);

    internal static string? FindOtherRenameConsumer(WorkspaceReferenceRequest request, IReadOnlyCollection<string> helperPaths, string? knownRoot,
        CancellationToken token, IReadOnlySet<string>? owningSources = null)
    {
        if (request.Root is not { } root) return null;
        var helpers = helperPaths.ToHashSet(Paths);
        var fileNames = helpers.Select(Path.GetFileName).OfType<string>().Distinct(Names).ToArray();
        var snapshots = request.Sources.Entries.Where(source => source.Path is not null)
            .Select(source => new WorkspaceScriptSnapshot(source.Path!, source.Text, 0)).ToArray();
        foreach (var candidate in snapshots)
        {
            token.ThrowIfCancellationRequested();
            var path = candidate.SourcePath;
            var isModule = path.EndsWith(".psm1", StringComparison.OrdinalIgnoreCase);
            if (Paths.Equals(path, knownRoot) || owningSources?.Contains(path) == true) continue;
            if (owningSources is null && (!isModule || !helpers.Any(helper => IsInside(Path.GetDirectoryName(path)!, helper)))) continue;
            if (!isModule && !path.EndsWith(".ps1", StringComparison.OrdinalIgnoreCase)) continue;
            var graph = new WorkspaceModuleExports(new(root, candidate, 0, snapshots), token);
            var proven = graph.ReadScriptModule(root, path, new(Names), new(Names));
            if (graph._reads.Any(read => helpers.Contains(read.Path)) || !proven &&
                (fileNames.Any(name => candidate.Text.Contains(name, StringComparison.OrdinalIgnoreCase)) ||
                 candidate.Text.Contains("Get-ChildItem", StringComparison.OrdinalIgnoreCase) &&
                 candidate.Text.Contains("PSScriptRoot", StringComparison.OrdinalIgnoreCase)) &&
                (isModule || ParseScript(candidate.Text, out _, out _) is not { } other ||
                    other.Find(node => node is CommandAst { InvocationOperator: TokenKind.Dot }, true) is not null))
                return Path.GetRelativePath(root, path);
        }
        return null;
    }
}
