using System.Management.Automation.Language;
using System.Text.RegularExpressions;

namespace PowerShellAnalyzer.PowerShell;

internal static class WorkspaceModuleFolderLoad
{
    internal const string Enumerate = "Get-ChildItem";
    internal const string ForEachItem = "ForEach-Object";
    internal const string JoinPath = "Join-Path";
    internal const string Select = "Select-Object";
    private const int MaxEntries = 512;
    private const int MaxFiles = 48;
    private const int MaxDirectories = 64;
    private const int MaxDepth = 8;
    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;
    private static readonly Regex Folder = new(@"\A(?:/[A-Za-z0-9_](?:[A-Za-z0-9_. -]*[A-Za-z0-9_-])?)*\z",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    internal sealed record Load(string FolderSuffix, bool Recursive, bool UsesLiteralPath, string[] Commands, string? LoopVariable = null);
    internal sealed record ListAssignment(string Variable, bool IsArray, Load Listing);
    internal sealed record ListLoop(string? Variable, string[] Lists, string? Command = null);
    internal sealed record BaseNameProjection(string[] Lists, string? Command = null);
    internal sealed record JoinedPath(string Relative, string Command);
    private sealed record Enumeration(string FolderSuffix, bool Recursive, bool UsesLiteralPath, string[] Commands);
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
                ? new(listing.FolderSuffix, listing.Recursive, listing.UsesLiteralPath, listing.Commands, loop.Variable) : null;
        }
        if (statement is PipelineAst { PipelineElements: [CommandAst list, CommandAst each] } && IsDotSourceStage(each) &&
            ReadEnumeration(list) is { } listingPipeline)
            return new(listingPipeline.FolderSuffix, listingPipeline.Recursive, listingPipeline.UsesLiteralPath,
                [.. listingPipeline.Commands, each.GetCommandName()!]);
        return null;
    }

    internal static ListAssignment? ParseListAssignment(StatementAst statement)
    {
        if (statement is not AssignmentStatementAst
            { Operator: TokenKind.Equals, Left: VariableExpressionAst { VariablePath.IsUnqualified: true } target } assignment ||
            !IsOrdinaryLoaderVariable(target.VariablePath.UserPath)) return null;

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
                new(listing.FolderSuffix, listing.Recursive, listing.UsesLiteralPath, listing.Commands)) : null;
    }

    internal static ListLoop? ParseListLoop(StatementAst statement)
    {
        if (ReadForEach(statement) is { Condition.PipelineElements: [var input] } loop && ListSequence(input) is { } lists)
            return new(loop.Variable, lists);
        return statement is PipelineAst { PipelineElements: [var source, CommandAst each] } &&
            IsDotSourceStage(each) && ListSequence(source) is { } pipelineLists
            ? new(null, pipelineLists, each.GetCommandName()) : null;
    }

    internal static BaseNameProjection? ReadBaseNames(ExpressionAst expression)
    {
        if (ReadMemberReceiver(expression, "BaseName") is { } variable && ReadListName(variable) is { } list)
            return new([list]);
        return ReadSinglePipeline(expression) is { PipelineElements: [var input, CommandAst selector] }
            ? ReadBaseNames(input, selector) : null;
    }

    internal static BaseNameProjection? ReadBaseNames(CommandBaseAst input, CommandAst selector)
    {
        if (ListSequence(input) is not { } lists) return null;
        var selectsProperty = IsCommand(selector, Select, "Microsoft.PowerShell.Utility") && HasBaseNameArgument(selector, "ExpandProperty");
        var enumeratesProperty = IsCommand(selector, ForEachItem, "Microsoft.PowerShell.Core") &&
            (HasBaseNameArgument(selector, "MemberName") ||
                selector.CommandElements is [_, StringConstantExpressionAst literal] && Names.Equals(literal.Value, "BaseName") ||
                ReadProcessAction(selector) is PipelineAst
                    { PipelineElements: [CommandExpressionAst { Redirections.Count: 0, Expression: var access }] } &&
                ReadMemberReceiver(access, "BaseName") is { } item && IsPipelineItem(item.VariablePath.UserPath));
        return selectsProperty || enumeratesProperty ? new(lists, selector.GetCommandName()) : null;
    }

    private static bool HasBaseNameArgument(CommandAst command, string parameter) => command.CommandElements switch
    {
        [_, CommandParameterAst { Argument: null } flag, StringConstantExpressionAst member] =>
            Names.Equals(flag.ParameterName, parameter) && Names.Equals(member.Value, "BaseName"),
        [_, CommandParameterAst { Argument: StringConstantExpressionAst member } flag] =>
            Names.Equals(flag.ParameterName, parameter) && Names.Equals(member.Value, "BaseName"),
        _ => false
    };

    private static string[]? ListSequence(CommandBaseAst input)
    {
        if (input is not CommandExpressionAst { Redirections.Count: 0, Expression: var expression }) return null;
        var lists = new List<string>();
        return Read(expression, depth: 0) ? lists.ToArray() : null;

        bool Read(ExpressionAst item, int depth)
        {
            if (depth > MaxDepth || lists.Count == MaxDepth) return false;
            if (ReadListName(item) is { } name)
            {
                if (lists.Contains(name, Names)) return false;
                lists.Add(name);
                return true;
            }
            if (ReadSinglePipeline(item) is { PipelineElements: [CommandExpressionAst { Redirections.Count: 0, Expression: var grouped }] })
                return Read(grouped, depth + 1);
            return item is BinaryExpressionAst { Operator: TokenKind.Plus } plus &&
                Read(plus.Left, depth + 1) && Read(plus.Right, depth + 1);
        }
    }

    private static PipelineAst? ReadSinglePipeline(ExpressionAst expression) => expression switch
    {
        ParenExpressionAst { Pipeline: PipelineAst pipeline } => pipeline,
        ArrayExpressionAst { SubExpression: { Traps: null or { Count: 0 }, Statements: [PipelineAst pipeline] } } => pipeline,
        _ => null
    };

    private static string? ReadListName(ExpressionAst expression) =>
        expression is VariableExpressionAst { Splatted: false, VariablePath.IsUnqualified: true } variable &&
        IsOrdinaryLoaderVariable(variable.VariablePath.UserPath) ? variable.VariablePath.UserPath : null;

    private static (string Variable, PipelineAst Condition)? ReadForEach(StatementAst statement) =>
        statement is ForEachStatementAst
        {
            Label: null, Flags: ForEachFlags.None, ThrottleLimit: null,
            Variable: { VariablePath.IsUnqualified: true } variable,
            Condition: PipelineAst pipeline,
            Body: { Traps: null or { Count: 0 }, Statements: [var body] }
        } && IsOrdinaryLoaderVariable(variable.VariablePath.UserPath) &&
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
        return Folder.IsMatch(folder) ? new(folder.TrimStart('/'), recursive, literal,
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

    internal static JoinedPath? ReadJoinedPath(ExpressionAst? expression) => NormalizeJoin(ReadLiteralScriptRootJoin(expression));

    internal static JoinedPath? ReadJoinedPath(CommandAst command) => NormalizeJoin(ReadLiteralScriptRootJoinCommand(command));

    private static JoinedPath? NormalizeJoin(JoinedPath? literal)
    {
        if (literal is null) return null;
        var relative = literal.Relative.Replace('\\', '/');
        var suffix = relative == "*.ps1" ? string.Empty : relative.EndsWith("/*.ps1", StringComparison.Ordinal) ? relative[..^6] : relative;
        return Folder.IsMatch(suffix.Length == 0 ? string.Empty : "/" + suffix) && !relative.StartsWith('/')
            ? literal with { Relative = relative } : null;
    }

    internal static JoinedPath? ReadLiteralScriptRootJoin(ExpressionAst? expression) =>
        expression is ParenExpressionAst { Pipeline: PipelineAst { Background: false, PipelineElements: [CommandAst command] } }
            ? ReadLiteralScriptRootJoinCommand(command) : null;

    internal static JoinedPath? ReadLiteralScriptRootJoinCommand(CommandAst command)
    {
        if (!IsCommand(command, JoinPath, "Microsoft.PowerShell.Management")) return null;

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

        return new(literal.Value, command.GetCommandName()!);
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

    private static StatementAst? ReadProcessAction(CommandAst command) => ReadProcessBody(command) is
        { EndBlock: { Unnamed: true, Traps: null or { Count: 0 }, Statements: [var action] },
            ParamBlock: null, BeginBlock: null, ProcessBlock: null, CleanBlock: null, DynamicParamBlock: null,
            UsingStatements.Count: 0, Attributes.Count: 0 } ? action : null;

    private static bool IsDotSourceStage(CommandAst command) => IsCommand(command, ForEachItem, "Microsoft.PowerShell.Core") &&
        ReadProcessAction(command) is { } action && DotsFullName(action, IsPipelineItem);

    private static bool IsPipelineItem(string name) => Names.Equals(name, "_") || Names.Equals(name, "PSItem");

    private static bool DotsFullName(StatementAst statement, Func<string, bool> matches) =>
        WorkspaceModuleExports.GetDirectCommand(statement) is { InvocationOperator: TokenKind.Dot, CommandElements:
            [ExpressionAst access] } && ReadMemberReceiver(access, "FullName") is { } item && matches(item.VariablePath.UserPath);

    private static VariableExpressionAst? ReadMemberReceiver(ExpressionAst expression, string name) =>
        expression.GetType() == typeof(MemberExpressionAst) && expression is MemberExpressionAst
        { Static: false, NullConditional: false, Expression: VariableExpressionAst { Splatted: false, VariablePath.IsUnqualified: true } item,
            Member: StringConstantExpressionAst member } && Names.Equals(member.Value, name) ? item : null;

    internal static string? AliasTarget(string name) => name.ToUpperInvariant() switch
    {
        "%" or "FOREACH" => ForEachItem,
        "SELECT" => Select,
        _ => null
    };

    internal static string NativeName(string name) => AliasTarget(name) ?? name[(name.LastIndexOf('\\') + 1)..];

    private static bool IsCommand(CommandAst command, string name, string module) =>
        command is { InvocationOperator: TokenKind.Unknown, Redirections.Count: 0, CommandElements:
            [StringConstantExpressionAst { StringConstantType: StringConstantType.BareWord } word, ..] } &&
        word.Value == word.Extent.Text && (Names.Equals(word.Value, name) || Names.Equals(word.Value, $"{module}\\{name}") ||
            Names.Equals(AliasTarget(word.Value), name));

    internal static bool IsOrdinaryLoaderVariable(string name) => CommandSignatureContext.IsBareName(name) &&
        !name.StartsWith("PS", StringComparison.OrdinalIgnoreCase) && !name.EndsWith("Preference", StringComparison.OrdinalIgnoreCase) &&
        !new[] { "_", "true", "false", "null", "foreach", "switch", "input", "ExecutionContext", "env", "Host", "HOME", "PID", "Error",
            "Args", "Matches", "MyInvocation", "PWD", "PROFILE", "ShellId", "StackTrace", "IsLinux", "IsMacOS", "IsWindows", "IsCoreCLR" }
            .Contains(name, Names);
}
