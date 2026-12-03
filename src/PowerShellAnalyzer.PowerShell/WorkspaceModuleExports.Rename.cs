using System.Management.Automation;
using System.Management.Automation.Language;

namespace PowerShellAnalyzer.PowerShell;

internal sealed partial class WorkspaceModuleExports
{
    internal static bool ReadLiteralRenameMetadata(string workspace, string modulePath, string sourcePath,
        string source, string previous, string proposed, List<StringConstantExpressionAst> edits)
    {
        if (IsLoaderBinding(proposed)) return false;
        if (Paths.Equals(modulePath, sourcePath))
        {
            if (ParseScript(source, out _, out _) is not { EndBlock.Statements: { } statements }) return false;
            foreach (var statement in statements)
            {
                if (statement is FunctionDefinitionAst || IsLiteralInitializer(statement)) continue;
                if (GetDirectCommand(statement) is not { InvocationOperator: TokenKind.Unknown } command) return false;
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
                    if (!ReadExportCommand(command, [], [], _ => null)) return false;
                    for (var index = 1; index < command.CommandElements.Count; index += 2)
                        if (command.CommandElements[index] is CommandParameterAst flag && Names.Equals(flag.ParameterName, "Function") &&
                            !ReadFunctionPatterns((ExpressionAst)command.CommandElements[index + 1])) return false;
                }
                else return false;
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
}
