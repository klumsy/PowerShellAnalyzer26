using System.Management.Automation.Language;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.PowerShell;

internal static partial class SourceVariableNavigationResolver
{
    private const int MaximumRenameSourceLength = 256 * 1024;
    private const string AmbiguousScope = "A nested scope, parameter, or dynamic variable access makes this rename ambiguous. Nothing was edited.";
    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;
    private static readonly HashSet<string> ReservedLocalNames = new(Names)
    {
        "_", "args", "ConsoleFileName", "EnabledExperimentalFeatures", "Error", "ErrorView", "Event", "EventArgs",
        "EventSubscriber", "ExecutionContext", "false", "foreach", "FormatEnumerationLimit", "HOME", "Host", "input",
        "IsCoreCLR", "IsLinux", "IsMacOS", "IsWindows", "LastExitCode", "Matches", "MaximumAliasCount",
        "MaximumDriveCount", "MaximumErrorCount", "MaximumFunctionCount", "MaximumHistoryCount", "MaximumVariableCount",
        "MyInvocation", "NestedPromptLevel", "null", "OFS", "OutputEncoding", "PID", "PROFILE", "PWD", "Sender",
        "ShellId", "StackTrace", "switch", "this", "true"
    };
    private static readonly HashSet<string> ByNameCommands = new(Names)
    {
        "Clear-Variable", "Get-Variable", "New-Variable", "Remove-Variable", "Set-Variable", "cv", "gv", "nv", "rv", "sv",
        "Invoke-Expression", "iex", "Set-Alias", "New-Alias", "sal", "nal", "Export-ModuleMember", "Tee-Object", "tee"
    };
    private static readonly HashSet<string> ByNameMembers = new(Names)
    {
        "GetNewClosure", "GetVariable", "SetVariable", "PSVariable", "InvokeScript"
    };
    private static readonly string[] VariableParameters =
        ["OutVariable", "ErrorVariable", "WarningVariable", "InformationVariable", "PipelineVariable", "ov", "ev", "wv", "iv", "pv"];

    internal static WorkspaceRenameAnalysis AnalyzeRename(WorkspaceSource source, int caret, string newName, CancellationToken token)
    {
        if (!IsPlainName(newName) || IsReserved(newName))
            return Reject("Use 1 to 128 ASCII letters, digits, or underscores, starting with a letter or underscore. Omit the dollar sign and avoid built-in names and the PS prefix.");
        if (source.Text.Length > MaximumRenameSourceLength)
            return Reject("This draft is too large to review a local variable rename.");

        token.ThrowIfCancellationRequested();
        var masked = PowerShellScriptParseService.MaskWorkspaceModulePreamble(source.Text);
        if (PowerShellScriptParseService.ParseGuardedEditorSource(masked, out _, out var errors) is not { } root ||
            errors.Length > 0)
            return Reject("Resolve parse errors before renaming a local variable.");

        // Inspect the entire function, including inline parameter defaults and any nested scopes.
        var nodes = root.FindAll(node => node is VariableExpressionAst or CommandAst or CommandParameterAst or
            StringConstantExpressionAst or ExpandableStringExpressionAst or MemberExpressionAst or TrapStatementAst or HashtableAst,
            searchNestedScriptBlocks: true).ToArray();
        if (SelectVariable(nodes.OfType<VariableExpressionAst>().ToArray(), caret) is not { } selected ||
            ParseName(selected) is not { } local || !IsPlainName(local.Name) || IsReserved(local.Name) ||
            FindOwner(selected, root) is not { Parent: FunctionDefinitionAst { IsFilter: false, IsWorkflow: false } function } body ||
            body is not { BeginBlock: null, ProcessBlock: null, DynamicParamBlock: null, CleanBlock: null, EndBlock.Unnamed: true })
            return Reject("Put the caret on an ordinary local variable inside a function. Parameters, built-in variables, and script scope are not renamed.");
        if (Names.Equals(local.Name, newName)) return Reject("Choose a different variable name, not just different capitalization.");

        var start = function.Extent.StartOffset;
        var end = function.Extent.EndOffset;
        var functionName = function.Name[(function.Name.IndexOf(':') + 1)..];
        var sites = new List<Site>();
        var otherFunctions = new Dictionary<ScriptBlockAst, List<Site>>(ReferenceEqualityComparer.Instance);
        var hasSplat = nodes.OfType<VariableExpressionAst>().Any(node => node.Splatted &&
            node.Extent.StartOffset >= start && node.Extent.EndOffset <= end);
        foreach (var node in nodes)
        {
            token.ThrowIfCancellationRequested();
            if (node.Extent.StartOffset < start || node.Extent.EndOffset > end)
            {
                if (node is CommandAst { InvocationOperator: TokenKind.Dot } dot &&
                    Names.Equals(CommandLeaf(dot.GetCommandName()), functionName))
                    return Reject("This function is dot-invoked in the draft, so its variables may belong to the caller.");
                if (node is CommandAst caller && MaySetAllScope(caller))
                    return Reject("A variable declaration in this draft may be shared across scopes.");
                if (node is VariableExpressionAst other && ParseName(other) is { } otherName &&
                    (Names.Equals(otherName.Name, local.Name) || Names.Equals(otherName.Name, newName)) &&
                    FindOwner(other, root) is { Parent: FunctionDefinitionAst } otherBody &&
                    Classify(other, otherName.ExplicitLocal) is { } otherSite)
                {
                    if (!otherFunctions.TryGetValue(otherBody, out var others))
                        otherFunctions.Add(otherBody, others = []);
                    others.Add(otherSite);
                }
                continue;
            }

            if (node is VariableExpressionAst variable)
            {
                var path = variable.VariablePath.UserPath;
                var name = path[(path.IndexOf(':') + 1)..];
                if (path.StartsWith("variable:", StringComparison.OrdinalIgnoreCase)) return Reject(AmbiguousScope);
                if (!Names.Equals(name, local.Name) && !Names.Equals(name, newName)) continue;
                if (ParseName(variable) is not { } parsed)
                {
                    if (variable.Parent is UsingExpressionAst || path.StartsWith("using:", StringComparison.OrdinalIgnoreCase))
                        return Reject(AmbiguousScope);
                    continue; // Explicit script, global and other provider paths are not locals.
                }
                if (Classify(variable, parsed.ExplicitLocal) is not { } site ||
                    !ReferenceEquals(FindOwner(variable, root), body) || site.Access == Access.Parameter ||
                    IsParameterDefault(variable))
                    return Reject(AmbiguousScope);
                if (Names.Equals(name, newName))
                    return Reject($"The name ${newName} is already used in this function.");
                sites.Add(site);
            }
            else if (UsesIndirectScope(node) || hasSplat && node is HashtableAst table &&
                table.KeyValuePairs.Any(pair => pair.Item1 is StringConstantExpressionAst key && IsVariableParameter(key.Value)))
                return Reject(AmbiguousScope);
        }

        sites.Sort((left, right) => left.Node.Extent.StartOffset.CompareTo(right.Node.Extent.StartOffset));
        if (sites.Count == 0 || sites[0].Initializer is not AssignmentStatementAst ||
            !ReferenceEquals(sites[0].Block, body.EndBlock) || sites.Skip(1).Any(site => !Precedes(sites[0], site)))
            return Reject($"Initialize ${local.Name} with a direct function-body assignment before using it elsewhere.");

        // An unqualified read in a sibling function can see a caller's local through dynamic scope.
        foreach (var (otherBody, others) in otherFunctions)
        {
            token.ThrowIfCancellationRequested();
            foreach (var group in others.GroupBy(site => ParseName(site.Node)!.Value.Name, Names))
            {
                if (group.All(site => site.ExplicitLocal)) continue;
                var first = group.MinBy(site => site.Node.Extent.StartOffset)!;
                if (first.Access == Access.Parameter && group.All(site => site.Access == Access.Parameter || !IsParameterDefault(site.Node)))
                    continue;
                if (first.Initializer is not AssignmentStatementAst || !ReferenceEquals(first.Block, otherBody.EndBlock) ||
                    group.Any(site => !ReferenceEquals(site, first) && !Precedes(first, site)))
                    return Reject("Another function reads a matching name without its own verified local binding.");
            }
        }

        var entries = new List<WorkspaceReference>(sites.Count);
        foreach (var site in sites)
        {
            token.ThrowIfCancellationRequested();
            var extent = site.Node.Extent;
            var spelling = source.Text.AsSpan(extent.StartOffset, extent.EndOffset - extent.StartOffset);
            var relative = spelling.Length >= 2 && spelling[1] == '{' ? 2 : 1;
            var braces = relative == 2;
            var path = site.Node.VariablePath.UserPath;
            relative += path.IndexOf(':') + 1;
            if (spelling.IsEmpty || spelling[0] is not ('$' or '@') || braces && spelling[^1] != '}' ||
                relative + local.Name.Length != spelling.Length - (braces ? 1 : 0) ||
                !spelling.Slice(relative, local.Name.Length).Equals(local.Name, StringComparison.OrdinalIgnoreCase) ||
                !spelling.Equals(extent.Text, StringComparison.Ordinal))
                return Reject("A variable uses an unsupported spelling. Nothing was edited.");

            entries.Add(Project(source, site, entries.Count == 0) with
            {
                Offset = extent.StartOffset + relative,
                Length = local.Name.Length,
                Column = extent.StartColumnNumber + relative
            });
        }

        return new(new(local.Name, entries, 0, false, null) { IsSourceVariable = true },
            $"Review {entries.Count} edits in {function.Name}. Dynamic calls and other files are not analyzed.");
    }

    private static bool UsesIndirectScope(Ast node) => node switch
    {
        CommandAst command => command.InvocationOperator is TokenKind.Dot or TokenKind.Ampersand ||
            ByNameCommands.Contains(CommandLeaf(command.GetCommandName())),
        CommandParameterAst parameter => IsVariableParameter(parameter.ParameterName),
        StringConstantExpressionAst literal => literal.Value.Contains("variable:", StringComparison.OrdinalIgnoreCase),
        ExpandableStringExpressionAst expandable => expandable.Value.Contains("variable:", StringComparison.OrdinalIgnoreCase),
        MemberExpressionAst { Member: StringConstantExpressionAst member } expression =>
            ByNameMembers.Contains(member.Value) || Names.Equals(member.Value, "Create") &&
            expression.Expression is TypeExpressionAst type &&
            (Names.Equals(type.TypeName.FullName, "scriptblock") || Names.Equals(type.TypeName.FullName, "System.Management.Automation.ScriptBlock")),
        TrapStatementAst => true,
        _ => false
    };

    private static bool IsVariableParameter(string name) => VariableParameters.Any(candidate =>
        candidate.StartsWith(name, StringComparison.OrdinalIgnoreCase));

    private static bool MaySetAllScope(CommandAst command)
    {
        var name = CommandLeaf(command.GetCommandName());
        return (Names.Equals(name, "New-Variable") || Names.Equals(name, "Set-Variable") || Names.Equals(name, "nv") || Names.Equals(name, "sv")) &&
            command.CommandElements.OfType<CommandParameterAst>().Any(parameter =>
                "Option".StartsWith(parameter.ParameterName, StringComparison.OrdinalIgnoreCase));
    }

    private static string CommandLeaf(string? name) =>
        name is null ? "" : name[(name.LastIndexOfAny(['\\', '/']) + 1)..];

    private static bool IsPlainName(string name) => name.Length is > 0 and <= 128 &&
        (char.IsAsciiLetter(name[0]) || name[0] == '_') && name.All(ch => char.IsAsciiLetterOrDigit(ch) || ch == '_');

    private static bool IsReserved(string name) => ReservedLocalNames.Contains(name) ||
        name.StartsWith("PS", StringComparison.OrdinalIgnoreCase) || name.EndsWith("Preference", StringComparison.OrdinalIgnoreCase);

    internal static bool CanRenameParameterVariable(string name) => IsPlainName(name) && !IsReserved(name);

    internal static bool IsIndirectRenameAccess(Ast node) => UsesIndirectScope(node) ||
        node is HashtableAst table && table.KeyValuePairs.Any(pair =>
            pair.Item1 is StringConstantExpressionAst key && IsVariableParameter(key.Value));

    internal static bool MayReadCallerParameter(VariableExpressionAst variable, ScriptBlockAst root, string oldName, string newName)
    {
        if (ParseName(variable) is not { ExplicitLocal: false, Name: var name } ||
            !Names.Equals(name, oldName) && !Names.Equals(name, newName) ||
            ReferenceEquals(FindOwner(variable, root), root)) return false;
        if (Classify(variable, false) is { Access: Access.Parameter or Access.Write }) return false;
        if (FindOwner(variable, root) is not { } owner || IsParameterDefault(variable)) return true;
        var parameters = owner.ParamBlock?.Parameters ?? (owner.Parent as FunctionDefinitionAst)?.Parameters;
        if (parameters?.Any(parameter => Names.Equals(parameter.Name.VariablePath.UserPath, name)) == true) return false;
        var read = Classify(variable, false)!;
        return !owner.FindAll(node => node is VariableExpressionAst, searchNestedScriptBlocks: false).Cast<VariableExpressionAst>()
            .Any(candidate => ReferenceEquals(FindOwner(candidate, root), owner) && ParseName(candidate) is { Name: var local } &&
                Names.Equals(local, name) && Classify(candidate, false) is { Initializer: not null } initializer &&
                Precedes(initializer, read));
    }

    private static WorkspaceRenameAnalysis Reject(string message) => new(null, message);
}
