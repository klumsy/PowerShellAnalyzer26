using System.Management.Automation.Language;
using System.Text.RegularExpressions;

namespace PowerShellAnalyzer.PowerShell;

internal static class WorkspaceModuleFolderLoad
{
    internal const string Enumerate = "Get-ChildItem";
    internal const string ForEachItem = "ForEach-Object";
    internal const string JoinPath = "Join-Path";
    private const int MaxEntries = 512;
    private const int MaxFiles = 48;
    private const int MaxDirectories = 64;
    private const int MaxDepth = 8;
    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;
    private static readonly Regex Folder = new(@"\A(?:/[A-Za-z0-9_](?:[A-Za-z0-9_. -]*[A-Za-z0-9_-])?)*\z",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    internal sealed record Load(string FolderSuffix, bool Recursive, string[] Commands, string? LoopVariable = null);
    internal sealed record ListAssignment(string Variable, bool IsArray, Load Listing);
    internal sealed record ListLoop(string Variable, string[] Lists);
    internal sealed record JoinedPath(string Relative, string Command);
    private sealed record Enumeration(string FolderSuffix, bool Recursive, string[] Commands);
    internal sealed record DirectoryVersion(string Path, DiskSiblingSource.Stamp Stamp);
    internal sealed record Snapshot(string Path, bool Recursive, DirectoryVersion[] Directories, string[] Files)
    {
        public bool IsCurrent(CancellationToken token) => Read(Path, token, Recursive) is { } current &&
            current.Directories.SequenceEqual(Directories) && current.Files.SequenceEqual(Files, StringComparer.Ordinal);
    }

    internal static Load? Parse(StatementAst statement)
    {
        if (ReadForEach(statement) is { } loop && ReadEnumerationCommand(loop.Condition) is { } enumerate)
        {
            return ReadEnumeration(enumerate) is { } listing
                ? new(listing.FolderSuffix, listing.Recursive, listing.Commands, loop.Variable) : null;
        }
        if (statement is PipelineAst { PipelineElements: [CommandAst list, CommandAst each] } &&
            IsCommand(each, ForEachItem, "Microsoft.PowerShell.Core") &&
            ReadProcessBody(each) is { EndBlock: { Unnamed: true, Traps: null or { Count: 0 }, Statements: [var action] },
                ParamBlock: null, BeginBlock: null, ProcessBlock: null, CleanBlock: null, DynamicParamBlock: null,
                UsingStatements.Count: 0, Attributes.Count: 0 } &&
            DotsFullName(action, name => Names.Equals(name, "_") || Names.Equals(name, "PSItem")) &&
            ReadEnumeration(list) is { } listingPipeline)
            return new(listingPipeline.FolderSuffix, listingPipeline.Recursive, [.. listingPipeline.Commands, each.GetCommandName()!]);
        return null;
    }

    internal static ListAssignment? ParseListAssignment(StatementAst statement)
    {
        if (statement is not AssignmentStatementAst
            { Operator: TokenKind.Equals, Left: VariableExpressionAst { VariablePath.IsUnqualified: true } target } assignment ||
            !IsOrdinaryLoopVariable(target.VariablePath.UserPath)) return null;

        var command = assignment.Right switch
        {
            PipelineAst pipeline => ReadEnumerationCommand(pipeline),
            CommandExpressionAst { Redirections.Count: 0, Expression: ArrayExpressionAst
                { SubExpression: { Traps: null or { Count: 0 }, Statements: [var inner] } } } =>
                WorkspaceModuleExports.GetDirectCommand(inner),
            _ => null
        };
        // The nonrecursive snapshot fails on a matching directory, even when the
        // author omits -File. Recursive listings still require that switch.
        return command is not null && ReadEnumeration(command) is { } listing
            ? new(target.VariablePath.UserPath, assignment.Right is CommandExpressionAst,
                new(listing.FolderSuffix, listing.Recursive, listing.Commands)) : null;
    }

    internal static ListLoop? ParseListLoop(StatementAst statement)
    {
        if (ReadForEach(statement) is not { } loop || loop.Condition.PipelineElements is not
            [CommandExpressionAst { Redirections.Count: 0, Expression: var sequence }]) return null;

        if (sequence is ArrayExpressionAst
            { SubExpression: { Traps: null or { Count: 0 }, Statements: [PipelineAst
                { PipelineElements: [CommandExpressionAst { Redirections.Count: 0, Expression: var content }] }] } })
            sequence = content;

        if (ReadListName(sequence) is { } list) return new(loop.Variable, [list]);
        return sequence is BinaryExpressionAst { Operator: TokenKind.Plus } plus &&
            ReadListName(plus.Left) is { } left && ReadListName(plus.Right) is { } right && !Names.Equals(left, right)
            ? new(loop.Variable, [left, right]) : null;
    }

    internal static string? ReadBaseNameList(ExpressionAst value) =>
        value.GetType() == typeof(MemberExpressionAst) && value is MemberExpressionAst
        { Static: false, NullConditional: false, Member: StringConstantExpressionAst { Value: var member } } property &&
        Names.Equals(member, "BaseName") ? ReadListName(property.Expression) : null;

    private static string? ReadListName(ExpressionAst expression) =>
        expression is VariableExpressionAst { Splatted: false, VariablePath.IsUnqualified: true } variable &&
        IsOrdinaryLoopVariable(variable.VariablePath.UserPath) ? variable.VariablePath.UserPath : null;

    private static (string Variable, PipelineAst Condition)? ReadForEach(StatementAst statement) =>
        statement is ForEachStatementAst
        {
            Label: null, Flags: ForEachFlags.None, ThrottleLimit: null,
            Variable: { VariablePath.IsUnqualified: true } variable,
            Condition: PipelineAst pipeline,
            Body: { Traps: null or { Count: 0 }, Statements: [var body] }
        } && IsOrdinaryLoopVariable(variable.VariablePath.UserPath) &&
        DotsFullName(body, name => Names.Equals(name, variable.VariablePath.UserPath))
            ? (variable.VariablePath.UserPath, pipeline) : null;

    private static CommandAst? ReadEnumerationCommand(PipelineAst condition) => condition.PipelineElements switch
    {
        [CommandAst command] => command,
        [CommandExpressionAst { Redirections.Count: 0, Expression: ParenExpressionAst { Pipeline: PipelineAst inner } }] =>
            WorkspaceModuleExports.GetDirectCommand(inner),
        [CommandExpressionAst { Redirections.Count: 0, Expression: ArrayExpressionAst {
            SubExpression: { Traps: null or { Count: 0 }, Statements: [var inner] } } }] =>
            WorkspaceModuleExports.GetDirectCommand(inner),
        _ => null
    };

    internal static Snapshot? Read(string path, CancellationToken token, bool recursive = false)
    {
        try
        {
            var files = new List<string>();
            var folders = new List<DirectoryVersion>();
            var scanned = 0;
            if (!Visit(path, 0)) return null;
            files.Sort(StringComparer.Ordinal);
            folders.Sort((left, right) => StringComparer.Ordinal.Compare(left.Path, right.Path));
            return new(path, recursive, folders.ToArray(), files.ToArray());

            bool Visit(string directory, int depth)
            {
                token.ThrowIfCancellationRequested();
                if (depth > MaxDepth || folders.Count >= MaxDirectories ||
                    DiskSiblingSource.ReadDirectoryStamp(directory, token) is not { } before)
                    return false;
                folders.Add(new(directory, before));

                foreach (var entry in new DirectoryInfo(directory).EnumerateFileSystemInfos())
                {
                    token.ThrowIfCancellationRequested();
                    if (++scanned > MaxEntries) return false;
                    var script = entry.Name.EndsWith(".ps1", StringComparison.OrdinalIgnoreCase);
                    if (!recursive && !script) continue;
                    var attributes = entry.Attributes;
                    if (recursive)
                    {
                        // The filesystem provider does not descend into hidden directories without -Force.
                        if ((attributes & FileAttributes.Hidden) != 0) continue;
                        if ((attributes & FileAttributes.ReparsePoint) != 0) return false;
                        if ((attributes & FileAttributes.Directory) != 0)
                        {
                            if (entry.Name.IndexOfAny(['[', ']', '*', '?', '\\']) >= 0 ||
                                (attributes & (FileAttributes.System | FileAttributes.Device)) != 0 ||
                                !Visit(entry.FullName, depth + 1))
                                return false;
                            continue;
                        }
                    }

                    if (!script) continue;
                    // Case variants and provider-specific exclusions are not safe to approximate.
                    if (files.Count == MaxFiles || !entry.Name.EndsWith(".ps1", StringComparison.Ordinal) || entry.Name.StartsWith('.') ||
                        recursive && entry.Name.IndexOfAny(['[', ']', '*', '?', '\\']) >= 0 ||
                        (attributes & (FileAttributes.Directory | FileAttributes.Hidden | FileAttributes.System |
                            FileAttributes.ReparsePoint | FileAttributes.Device)) != 0)
                        return false;
                    files.Add(entry.FullName);
                }
                return DiskSiblingSource.ReadDirectoryStamp(directory, token) == before;
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    private static Enumeration? ReadEnumeration(CommandAst command)
    {
        if (!IsCommand(command, Enumerate, "Microsoft.PowerShell.Management")) return null;
        ExpressionAst? path = null;
        var file = false;
        var filter = false;
        var literal = false;
        var recursive = false;
        var errorAction = false;
        for (var index = 1; index < command.CommandElements.Count; index++)
        {
            if (command.CommandElements[index] is CommandParameterAst { Argument: null } parameter)
            {
                var name = parameter.ParameterName;
                if (Names.Equals(name, "File") && !file) file = true;
                else if (Names.Equals(name, "Recurse") && !recursive) recursive = true;
                else if ((Names.Equals(name, "Path") || Names.Equals(name, "LiteralPath")) && path is null &&
                    ++index < command.CommandElements.Count && command.CommandElements[index] is ExpressionAst namedPath)
                {
                    path = namedPath;
                    literal = Names.Equals(name, "LiteralPath");
                }
                else if (Names.Equals(name, "Filter") && !filter && ++index < command.CommandElements.Count &&
                    command.CommandElements[index] is StringConstantExpressionAst { Value: "*.ps1" }) filter = true;
                else if (Names.Equals(name, "ErrorAction") && !errorAction && ++index < command.CommandElements.Count &&
                    command.CommandElements[index] is StringConstantExpressionAst action &&
                    (Names.Equals(action.Value, "SilentlyContinue") || Names.Equals(action.Value, "Stop"))) errorAction = true;
                else return null;
            }
            else if (path is null && command.CommandElements[index] is ExpressionAst positional)
                path = positional;
            else return null;
        }
        var joined = ReadJoinedPath(path);
        var relative = joined is not null ? "/" + joined.Relative : ReadInterpolatedPath(path);
        if (relative is null) return null;
        var glob = relative.EndsWith("/*.ps1", StringComparison.Ordinal);
        if (glob == filter || glob && literal || recursive && !(literal && file && filter)) return null;
        var folder = glob ? relative[..^6] : relative;
        return Folder.IsMatch(folder) ? new(folder.TrimStart('/'), recursive,
            joined is null ? [command.GetCommandName()!] : [command.GetCommandName()!, joined.Command]) : null;
    }

    private static string? ReadInterpolatedPath(ExpressionAst? expression)
    {
        if (expression is not ExpandableStringExpressionAst { StringConstantType: StringConstantType.DoubleQuoted or StringConstantType.BareWord,
                NestedExpressions: [VariableExpressionAst { VariablePath.IsUnqualified: true } root] } path ||
            !IsScriptRoot(root)) return null;

        var quote = path.StringConstantType == StringConstantType.DoubleQuoted ? 1 : 0;
        var raw = path.Extent.Text;
        if (raw.Length > 4096 || root.Extent.StartOffset != path.Extent.StartOffset + quote ||
            quote == 1 && (raw[0] != '"' || raw[^1] != '"')) return null;
        return raw[(quote + root.Extent.Text.Length)..(raw.Length - quote)].Replace('\\', '/');
    }

    internal static JoinedPath? ReadJoinedPath(ExpressionAst? expression)
    {
        if (expression is not ParenExpressionAst { Pipeline: PipelineAst { PipelineElements: [CommandAst command] } } ||
            !IsCommand(command, JoinPath, "Microsoft.PowerShell.Management")) return null;

        // Only the two-argument join is a proof, never -Resolve, an array, or a computed child.
        ExpressionAst? root = null;
        ExpressionAst? child = null;
        var positional = new List<ExpressionAst>(2);
        for (var index = 1; index < command.CommandElements.Count; index++)
        {
            if (command.CommandElements[index] is CommandParameterAst flag)
            {
                if (flag.Argument is not null || ++index >= command.CommandElements.Count ||
                    command.CommandElements[index] is not ExpressionAst value) return null;
                if (Names.Equals(flag.ParameterName, "Path") && root is null) root = value;
                else if (Names.Equals(flag.ParameterName, "ChildPath") && child is null) child = value;
                else return null;
            }
            else if (command.CommandElements[index] is ExpressionAst argument && positional.Count < 2) positional.Add(argument);
            else return null;
        }
        foreach (var argument in positional)
        {
            if (root is null) root = argument;
            else if (child is null) child = argument;
            else return null;
        }
        if (root is not VariableExpressionAst variable || !IsScriptRoot(variable) ||
            child is not StringConstantExpressionAst literal || literal.Value.Length is 0 or > 4096) return null;

        var relative = literal.Value.Replace('\\', '/');
        var suffix = relative == "*.ps1" ? string.Empty : relative.EndsWith("/*.ps1", StringComparison.Ordinal) ? relative[..^6] : relative;
        return Folder.IsMatch(suffix.Length == 0 ? string.Empty : "/" + suffix) && !relative.StartsWith('/')
            ? new(relative, command.GetCommandName()!) : null;
    }

    private static bool IsScriptRoot(VariableExpressionAst root) => !root.Splatted && root.VariablePath.IsUnqualified &&
        Names.Equals(root.VariablePath.UserPath, "PSScriptRoot") &&
        (Names.Equals(root.Extent.Text, "$PSScriptRoot") || Names.Equals(root.Extent.Text, "${PSScriptRoot}"));

    private static ScriptBlockAst? ReadProcessBody(CommandAst command) => command.CommandElements switch
    {
        [_, ScriptBlockExpressionAst script] => script.ScriptBlock,
        [_, CommandParameterAst { Argument: null } flag, ScriptBlockExpressionAst script] when Names.Equals(flag.ParameterName, "Process") => script.ScriptBlock,
        _ => null
    };

    private static bool DotsFullName(StatementAst statement, Func<string, bool> matches) =>
        WorkspaceModuleExports.GetDirectCommand(statement) is { InvocationOperator: TokenKind.Dot, CommandElements:
            [MemberExpressionAst { Static: false, NullConditional: false,
                Expression: VariableExpressionAst { VariablePath.IsUnqualified: true } item,
                Member: StringConstantExpressionAst member } access] } && access.GetType() == typeof(MemberExpressionAst) &&
                matches(item.VariablePath.UserPath) && Names.Equals(member.Value, "FullName");

    private static bool IsCommand(CommandAst command, string name, string module) =>
        command is { InvocationOperator: TokenKind.Unknown, Redirections.Count: 0, CommandElements:
            [StringConstantExpressionAst { StringConstantType: StringConstantType.BareWord } word, ..] } &&
        word.Value == word.Extent.Text && (Names.Equals(word.Value, name) || Names.Equals(word.Value, $"{module}\\{name}"));

    private static bool IsOrdinaryLoopVariable(string name) => CommandSignatureContext.IsBareName(name) &&
        !name.StartsWith("PS", StringComparison.OrdinalIgnoreCase) && !name.EndsWith("Preference", StringComparison.OrdinalIgnoreCase) &&
        !new[] { "_", "true", "false", "null", "foreach", "switch", "input", "ExecutionContext", "env", "Host", "HOME", "PID", "Error",
            "Args", "Matches", "MyInvocation", "PWD", "PROFILE", "ShellId", "StackTrace", "IsLinux", "IsMacOS", "IsWindows", "IsCoreCLR" }
            .Contains(name, Names);
}
