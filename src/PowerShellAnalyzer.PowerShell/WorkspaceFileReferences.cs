using System.Management.Automation;
using System.Management.Automation.Language;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.PowerShell;

public static class WorkspaceFileReferences
{
    private const int MaximumSites = 512;
    private const string Requires = "#requires";
    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;
    private static readonly StringComparer Paths = OperatingSystem.IsWindows() ? Names : StringComparer.Ordinal;
    private static readonly string[] Extensions = [".ps1", ".psm1", ".psd1", ".ps1xml", ".json", ".csv", ".dll"];

    public static bool SupportsTarget(string path) => Extensions.Contains(Path.GetExtension(path), Names);

    public static Task<WorkspaceReferences?> FindAsync(string root, string target, WorkspaceSources catalog, CancellationToken token) =>
        Task.Run(() => Find(root, target, catalog, token), token);

    private static WorkspaceReferences? Find(string root, string target, WorkspaceSources catalog, CancellationToken token)
    {
        if (!SupportsTarget(target) || DiskSiblingSource.NormalizeLocalPath(root) is not { } workspace ||
            DiskSiblingSource.NormalizeLocalPath(target) is not { } fullPath || !WorkspaceModuleExports.IsInside(workspace, fullPath) ||
            DiskSiblingSource.ReadFileStamp(fullPath, token) is not { } stamp) return null;

        var references = new List<WorkspaceReference>();
        var skipped = catalog.SkippedSources;
        var limited = catalog.LimitReached;
        foreach (var entry in catalog.Entries)
        {
            token.ThrowIfCancellationRequested();
            if (entry.Path is not { } path || !WorkspaceModuleExports.IsInside(workspace, path)) continue;

            // Neutralize dependencies before PowerShell parses the file. Using-clause ASTs were parsed as inert commands.
            var text = entry.Text;
            var masked = text.Replace(Requires, "#psamaskd", StringComparison.OrdinalIgnoreCase);
            var preamble = SyntaxOnlyDependencyPreamble.ReadUsingPreamble(masked, token);
            if (text.Length > DiskSiblingSource.MaximumBytes || PowerShellScriptParseService.ParsePassiveEditorText(preamble?.Text ?? masked,
                    out var tokens, out var errors) is not { } script || errors.Length != 0)
            {
                skipped++;
                continue;
            }

            var baseDirectory = Path.GetDirectoryName(path)!;
            var sites = new List<(int Offset, int Length, string Kind)>();
            var localCommands = new HashSet<string>(Names);
            if (preamble is not null)
            {
                foreach (var dependency in preamble.Dependencies)
                {
                    if (dependency.Module is { } module)
                        Add(module, "Using module", dependency.Start, RelativeSource.Explicit, allowModules: true);
                    if (dependency.Assembly is { } assembly)
                        Add(assembly, "Using assembly", dependency.Start);
                }
            }

            foreach (var comment in tokens.Where(item => item.Kind == TokenKind.Comment && item.Extent.Text.StartsWith("#psamaskd", StringComparison.Ordinal)))
            {
                token.ThrowIfCancellationRequested();
                var offset = comment.Extent.StartOffset;
                if (comment.Extent.Text.Length <= 4096 && text.AsSpan(offset).StartsWith(Requires, StringComparison.OrdinalIgnoreCase) &&
                    PowerShellScriptParseService.ParsePassiveEditorText("psaguard_" + comment.Extent.Text[Requires.Length..],
                        out _, out var directiveErrors) is { EndBlock.Statements: [var line] } && directiveErrors.Length == 0 &&
                    WorkspaceModuleExports.GetDirectCommand(line) is { } requirement)
                {
                    var operands = requirement.CommandElements;
                    for (var index = 1; index < operands.Count; index++)
                    {
                        if (operands[index] is CommandParameterAst flag && Names.Equals(flag.ParameterName, "Modules") &&
                            (flag.Argument ?? (index + 1 < operands.Count ? operands[index + 1] as ExpressionAst : null)) is { } value)
                            Add(value, "Requires module", offset, allowModules: true);
                    }
                }
            }

            if (Names.Equals(Path.GetExtension(path), ".psd1") && script.EndBlock is { Statements: [var data] } &&
                ReadExpression(data) is HashtableAst manifest && ReadFields(manifest) is { } fields && fields.ContainsKey("ModuleVersion"))
            {
                foreach (var (name, value) in fields)
                {
                    if (value is null) continue;
                    var member = ManifestField(name);
                    if (member is not null)
                        Add(value, member, 0, Names.Equals(name, "RequiredModules") ? RelativeSource.Explicit : RelativeSource.Manifest,
                            allowModules: Names.Equals(name, "NestedModules") || Names.Equals(name, "RequiredModules"), allowScriptRoot: true);
                }
            }
            else
            {
                foreach (var function in script.FindAll(node => node is FunctionDefinitionAst, searchNestedScriptBlocks: true).Cast<FunctionDefinitionAst>())
                    localCommands.Add(CommandSignatureContext.UnqualifiedName(function));
                var assignments = ReadAdjacentPathAssignments(script, token);
                foreach (var command in script.FindAll(node => node is CommandAst, searchNestedScriptBlocks: true).Cast<CommandAst>())
                {
                    token.ThrowIfCancellationRequested();
                    if (command.CommandElements is not [ExpressionAst name, ..]) continue;
                    assignments.TryGetValue(command, out var assignment);
                    if (command.InvocationOperator is TokenKind.Ampersand or TokenKind.Dot ||
                        command.InvocationOperator == TokenKind.Unknown && name is StringConstantExpressionAst literal &&
                            literal.StringConstantType == StringConstantType.BareWord && Path.IsPathFullyQualified(literal.Value))
                    {
                        if (Names.Equals(Path.GetExtension(fullPath), ".ps1"))
                            Add(name, command.InvocationOperator == TokenKind.Dot ? "Dot-source" : "Script call", 0,
                                allowScriptRoot: true, wildcard: false, assignment: assignment);
                    }
                    else if (command.InvocationOperator == TokenKind.Unknown && command.GetCommandName() is { } commandName &&
                        !localCommands.Contains(commandName) && ReadCommandPath(command) is { } argument)
                        Add(argument.Value, argument.Kind, 0, allowScriptRoot: true, allowModules: argument.ModuleSpecification,
                            wildcard: argument.Wildcard, assignment: assignment);
                }
            }

            if (sites.Count == 0) continue;
            if (!DiskSiblingSource.IsOrdinaryFile(path, token))
            {
                skipped++;
                continue;
            }
            foreach (var site in sites.OrderBy(item => item.Offset).DistinctBy(item => item.Offset))
            {
                if (references.Count == MaximumSites) { limited = true; break; }
                references.Add(CreateRow(entry, site.Offset, site.Length, site.Kind));
            }
            if (limited && references.Count == MaximumSites) break;

            void Add(ExpressionAst expression, string kind, int offset, RelativeSource relative = RelativeSource.None,
                bool allowModules = false, bool allowScriptRoot = false, bool wildcard = true, AssignedPath? assignment = null)
            {
                foreach (var operand in PathOperands(expression, allowModules, depth: 0))
                {
                    token.ThrowIfCancellationRequested();
                    var pathExpression = assignment is not null && operand is VariableExpressionAst
                        { Splatted: false, VariablePath.IsUnqualified: true } variable && Names.Equals(variable.VariablePath.UserPath, assignment.Name)
                        ? assignment.Value : operand;
                    if (ResolvePath(pathExpression, baseDirectory, relative, allowScriptRoot, wildcard, localCommands) is { } candidate &&
                        Paths.Equals(candidate, fullPath))
                        sites.Add((offset + operand.Extent.StartOffset, operand.Extent.EndOffset - operand.Extent.StartOffset, kind));
                }
            }
        }

        return DiskSiblingSource.IsCurrent(fullPath, stamp, token) ? new(Path.GetRelativePath(workspace, fullPath),
            references.AsReadOnly(), skipped, limited, new TargetWitness(fullPath, stamp)) : null;
    }

    private readonly record struct CommandPath(ExpressionAst Value, string Kind, bool ModuleSpecification, bool Wildcard);
    private sealed record AssignedPath(string Name, Ast Value);
    private enum RelativeSource { None, Explicit, Manifest }

    private static Dictionary<CommandAst, AssignedPath> ReadAdjacentPathAssignments(ScriptBlockAst script, CancellationToken token)
    {
        var paths = new Dictionary<CommandAst, AssignedPath>();
        foreach (var block in script.FindAll(node => node is NamedBlockAst or StatementBlockAst, searchNestedScriptBlocks: true))
        {
            var statements = block is NamedBlockAst named ? named.Statements : ((StatementBlockAst)block).Statements;
            for (var index = 0; index + 1 < statements.Count; index++)
            {
                token.ThrowIfCancellationRequested();
                // Only carry a simple assignment to the next statement in the same block, never across branches or commands.
                if (statements[index] is not AssignmentStatementAst { Operator: TokenKind.Equals, Left: VariableExpressionAst
                        { Splatted: false, VariablePath.IsUnqualified: true } target } assignment ||
                    !WorkspaceModuleFolderLoad.IsOrdinaryLoaderVariable(target.VariablePath.UserPath)) continue;
                var next = statements[index + 1] is AssignmentStatementAst { Operator: TokenKind.Equals, Left: VariableExpressionAst
                    { Splatted: false, VariablePath.IsUnqualified: true } } capture ? capture.Right : statements[index + 1];
                if (next is not PipelineAst { Background: false,
                        PipelineElements: [CommandAst { Redirections.Count: 0 } consumer, ..] }) continue;
                Ast? value = assignment.Right switch
                {
                    CommandExpressionAst { Redirections.Count: 0, Expression: StringConstantExpressionAst or
                        ExpandableStringExpressionAst or ParenExpressionAst } expression => expression.Expression,
                    PipelineAst { Background: false, PipelineElements: [CommandAst { Redirections.Count: 0 } command] } => command,
                    _ => null
                };
                if (value is not null) paths.Add(consumer, new(target.VariablePath.UserPath, value));
            }
        }
        return paths;
    }

    private static CommandPath? ReadCommandPath(CommandAst command)
    {
        if (command.GetCommandName() is not { } name || command.CommandElements.Any(ast => ast is VariableExpressionAst { Splatted: true }))
            return null;
        var module = IsStockName(name, "Core", "Import-Module");
        var content = IsStockName(name, "Management", "Get-Content");
        var csv = IsStockName(name, "Utility", "Import-Csv");
        if (!module && !content && !csv && !IsStockName(name, "Utility", "Import-PowerShellDataFile")) return null;

        var seen = new HashSet<string>(Names);
        var wildcard = !module;
        var moduleSpecification = false;
        ExpressionAst? path = null;
        var names = module ? new[] { "Name", "FullyQualifiedName" } : ["Path", "LiteralPath"];
        for (var i = 1; i < command.CommandElements.Count; i++)
        {
            if (command.CommandElements[i] is not CommandParameterAst flag)
            {
                if (path is not null || command.CommandElements[i] is not ExpressionAst positional) return null;
                path = positional;
                continue;
            }
            var parameter = flag.ParameterName;
            if (!seen.Add(parameter)) return null;
            if (IsSwitch(parameter)) continue;
            if (!names.Contains(parameter, Names) && !TakesValue(parameter)) return null;
            if ((flag.Argument ?? (++i < command.CommandElements.Count ? command.CommandElements[i] as ExpressionAst : null)) is not { } value)
                return null;
            if (!names.Contains(parameter, Names)) continue;
            if (path is not null) return null;
            path = value;
            moduleSpecification = Names.Equals(parameter, "FullyQualifiedName");
            wildcard &= !Names.Equals(parameter, "LiteralPath");
        }
        return path is null ? null : new(path, module ? "Import module" : content ? "Read file" : csv ? "Import CSV" : "Import data",
            moduleSpecification, wildcard);

        bool IsSwitch(string parameter) => (module && IsOneOf(parameter, "Force", "Global", "PassThru", "NoClobber", "DisableNameChecking", "AsCustomObject") ||
            content && IsOneOf(parameter, "Raw", "AsByteStream", "Wait") || csv && IsOneOf(parameter, "UseCulture") ||
            IsOneOf(parameter, "Verbose", "Debug", "WhatIf", "Confirm"));
        bool TakesValue(string parameter) => IsOneOf(parameter, "ErrorAction", "WarningAction", "InformationAction") ||
            module && IsOneOf(parameter, "RequiredVersion", "MinimumVersion", "MaximumVersion", "Prefix", "Scope", "ArgumentList", "Function", "Cmdlet", "Variable", "Alias") ||
            content && IsOneOf(parameter, "Encoding", "ReadCount", "TotalCount", "Tail", "Delimiter", "Filter", "Include", "Exclude") ||
            csv && IsOneOf(parameter, "Encoding", "Delimiter", "Header");
    }

    private static string? ResolvePath(Ast operand, string directory, RelativeSource relative, bool allowScriptRoot, bool wildcard,
        HashSet<string> localCommands)
    {
        var spelling = operand switch
        {
            StringConstantExpressionAst { StringConstantType: StringConstantType.BareWord or StringConstantType.DoubleQuoted or StringConstantType.SingleQuoted } literal => literal.Value,
            ExpandableStringExpressionAst expandable when allowScriptRoot => ScriptRootSuffix(expandable),
            ParenExpressionAst paren when allowScriptRoot => JoinSuffix(WorkspaceModuleFolderLoad.ReadLiteralScriptRootJoin(paren)),
            CommandAst command when allowScriptRoot => JoinSuffix(WorkspaceModuleFolderLoad.ReadLiteralScriptRootJoinCommand(command)),
            _ => null
        };
        if (spelling is not { Length: > 0 and <= 4096 } || spelling.StartsWith('~') || spelling.Contains("::", StringComparison.Ordinal) ||
            spelling.AsSpan().IndexOfAny("*?`") >= 0 || wildcard && WildcardPattern.ContainsWildcardCharacters(spelling) || spelling.Any(char.IsControl))
            return null;
        if (!OperatingSystem.IsWindows() && spelling.Contains('\\')) return null;
        if (OperatingSystem.IsWindows()) spelling = spelling.Replace('/', '\\');
        if (Path.IsPathFullyQualified(spelling))
            return operand is not StringConstantExpressionAst ? null : DiskSiblingSource.NormalizeLocalPath(spelling);
        if (spelling.Contains(':') || Path.IsPathRooted(spelling) || operand is StringConstantExpressionAst &&
            (relative == RelativeSource.None || relative == RelativeSource.Explicit && !WorkspaceRelativePath.IsExplicit(spelling))) return null;

        var parts = spelling.Split(Path.DirectorySeparatorChar);
        var start = 0;
        if (parts[start] == ".") start++;
        while (start < parts.Length && parts[start] == "..")
        {
            // The source file is checked separately without following links. Only leading parent steps are lexical.
            if (Path.GetDirectoryName(directory) is not { } parent) return null;
            directory = parent;
            start++;
        }
        if (start >= parts.Length || parts.Skip(start).Any(part => part is "" or "." or "..")) return null;
        return DiskSiblingSource.NormalizeLocalPath(Path.Combine(directory, Path.Combine(parts[start..])));

        string? JoinSuffix(WorkspaceModuleFolderLoad.JoinedPath? join) =>
            join is not null && !localCommands.Contains(join.Command) ? join.Relative.Replace('\\', '/') : null;
    }

    private static string? ScriptRootSuffix(ExpandableStringExpressionAst expression)
    {
        if (expression is not { StringConstantType: StringConstantType.DoubleQuoted or StringConstantType.BareWord,
                NestedExpressions: [VariableExpressionAst { VariablePath.IsUnqualified: true } variable] } ||
            !Names.Equals(variable.VariablePath.UserPath, "PSScriptRoot") ||
            !IsOneOf(variable.Extent.Text, "$PSScriptRoot", "${PSScriptRoot}")) return null;
        var quote = expression.StringConstantType == StringConstantType.DoubleQuoted ? 1 : 0;
        var start = variable.Extent.EndOffset - expression.Extent.StartOffset;
        var raw = expression.Extent.Text.AsSpan();
        if (variable.Extent.StartOffset != expression.Extent.StartOffset + quote || start >= raw.Length - quote ||
            raw[start] is not ('/' or '\\')) return null;
        var suffix = raw[(start + 1)..(raw.Length - quote)];
        return suffix.IndexOfAny("`$\"") < 0 ? suffix.ToString() : null;
    }

    private static IEnumerable<ExpressionAst> PathOperands(ExpressionAst expression, bool allowModules, int depth)
    {
        if (depth > 4) yield break;
        if (expression is HashtableAst map && allowModules && ReadFields(map) is { } fields &&
            fields.GetValueOrDefault("ModuleName") is { } module)
            yield return module;
        else if (expression is ArrayLiteralAst list)
        {
            foreach (var item in list.Elements.SelectMany(item => PathOperands(item, allowModules, depth + 1))) yield return item;
        }
        else if (expression is ArrayExpressionAst array)
        {
            foreach (var statement in array.SubExpression.Statements)
                if (ReadExpression(statement) is { } value)
                    foreach (var item in PathOperands(value, allowModules, depth + 1)) yield return item;
        }
        else yield return expression;
    }

    private static ExpressionAst? ReadExpression(StatementAst statement) =>
        statement is PipelineAst { PipelineElements: [CommandExpressionAst { Redirections.Count: 0 } expression] } ? expression.Expression : null;

    private static Dictionary<string, ExpressionAst?>? ReadFields(HashtableAst map)
    {
        var fields = new Dictionary<string, ExpressionAst?>(Names);
        foreach (var pair in map.KeyValuePairs)
            if (pair.Item1 is not StringConstantExpressionAst key || !fields.TryAdd(key.Value, ReadExpression(pair.Item2))) return null;
        return fields;
    }

    private static string? ManifestField(string name) => name.ToUpperInvariant() switch
    {
        "ROOTMODULE" or "MODULETOPROCESS" => "Manifest root",
        "NESTEDMODULES" => "Nested module",
        "REQUIREDMODULES" => "Required module",
        "SCRIPTSTOPROCESS" or "TYPESTOPROCESS" or "FORMATSTOPROCESS" or "REQUIREDASSEMBLIES" => "Manifest input",
        _ => null
    };

    private static bool IsStockName(string value, string module, string name) => Names.Equals(name, value) ||
        Names.Equals($"Microsoft.PowerShell.{module}\\{name}", value);

    private static bool IsOneOf(string value, params string[] names) => names.Contains(value, Names);

    private static WorkspaceReference CreateRow(WorkspaceSource source, int offset, int length, string kind)
    {
        var text = source.Text.AsSpan();
        var start = 0;
        var line = 1;
        for (var i = 0; i < offset; i++)
        {
            if (text[i] is not ('\r' or '\n')) continue;
            if (text[i] == '\r' && i + 1 < offset && text[i + 1] == '\n') i++;
            start = i + 1;
            line++;
        }
        var previewStart = Math.Max(start, offset - 64);
        if (previewStart > start && char.IsLowSurrogate(text[previewStart])) previewStart--;
        var preview = text[previewStart..];
        var newline = preview.IndexOfAny('\r', '\n');
        return new(source, offset, length, line, offset - start + 1,
            (previewStart > start ? "..." : "") + preview[..Math.Min(220, newline < 0 ? preview.Length : newline)].Trim().ToString(),
            false, null) { FileAccess = kind };
    }

    private sealed record TargetWitness(string Path, DiskSiblingSource.Stamp Stamp) : IDefinitionDiskWitness
    {
        public Task<bool> IsCurrentAsync(CancellationToken token) => Task.Run(() => DiskSiblingSource.IsCurrent(Path, Stamp, token), token);
    }
}
