using System.Management.Automation;
using System.Management.Automation.Language;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.PowerShell;

internal static partial class SplatKeyCompletion
{
    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;
    private static readonly Parameter[] CommonBindings =
    [
        Common("Verbose", "vb", isSwitch: true), Common("Debug", "db", isSwitch: true),
        Common("ErrorAction", "ea"), Common("ErrorVariable", "ev"),
        Common("WarningAction", "wa"), Common("WarningVariable", "wv"),
        Common("InformationAction", "infa"), Common("InformationVariable", "iv"),
        Common("ProgressAction", "proga"), Common("OutBuffer", "ob"),
        Common("OutVariable", "ov"), Common("PipelineVariable", "pv")
    ];

    internal static IEnumerable<(StringConstantExpressionAst Key, CommandAst Command)> ReadSourceParameterKeys(
        ScriptBlockAst script, Func<StringConstantExpressionAst, bool> include, CancellationToken token)
    {
        foreach (var table in script.FindAll(static node => node is HashtableAst, true).Cast<HashtableAst>())
        {
            token.ThrowIfCancellationRequested();
            var keys = table.KeyValuePairs.Select(pair => pair.Item1).OfType<StringConstantExpressionAst>()
                .Where(key => IsLiteralName(key) && CommandSignatureContext.IsBareName(key.Value) && include(key)).ToArray();
            if (keys.Length != 0 && ReadSourceSplat(table) is { } target)
                foreach (var key in keys) yield return (key, target.Command);
        }
    }

    internal static bool IsVerifiedSourceInitializer(StatementAst statement, CommandAst command) =>
        statement is AssignmentStatementAst { Right: CommandExpressionAst { Expression: HashtableAst table } } &&
        ReadSourceSplat(table) is { } target && ReferenceEquals(command, target.Command);

    internal static IEnumerable<(CommandAst Command, VariableExpressionAst Splat, StringConstantExpressionAst[] Keys)>
        ReadSourceParameterSplats(ScriptBlockAst script, CancellationToken token)
    {
        foreach (var table in script.FindAll(static node => node is HashtableAst, true).Cast<HashtableAst>())
        {
            token.ThrowIfCancellationRequested();
            if (ReadSourceSplat(table) is { } target)
                yield return (target.Command, target.Splat, table.KeyValuePairs.Select(pair => (StringConstantExpressionAst)pair.Item1).ToArray());
        }
    }

    private static SplatTarget? ReadSourceSplat(HashtableAst table)
    {
        if (table.Parent?.Parent is not AssignmentStatementAst { Left: VariableExpressionAst variable } ||
            IsReservedSplatVariable(variable.VariablePath.UserPath))
            return null;
        var keys = new HashSet<string>(Names);
        return table.KeyValuePairs.All(pair => pair.Item1 is StringConstantExpressionAst name && IsLiteralName(name) &&
            CommandSignatureContext.IsBareName(name.Value) && keys.Add(name.Value) && IsWorkspaceLiteral(pair.Item2))
            ? FindSplatTarget(table, allowWorkspaceScript: true) : null;
    }

    private static bool IsReservedSplatVariable(string name) =>
        new[] { "PSScriptRoot", "PSCommandPath", "PSDefaultParameterValues", "PSBoundParameters", "args", "input" }.Contains(name, Names);

    public static CompletionItem[] CompleteIfMissing(string source, int caret, CompletionItem[] baseline,
        Func<string, Func<string, bool>, CommandInfo?> resolveLoaded, CancellationToken cancellationToken,
        Func<string, bool>? hasLiveCommand = null)
    {
        if (baseline.Length != 0 || source.Length > 32_768 || caret <= 0 || caret >= source.Length)
        {
            return baseline;
        }

        var start = caret;
        var end = caret;
        while (start > 0 && IsNameCharacter(source[start - 1]))
        {
            start--;
        }
        while (end < source.Length && IsNameCharacter(source[end]))
        {
            end++;
        }

        var quoted = start > 0 && source[start - 1] is '\'' or '"';
        var quoteWidth = quoted ? 1 : 0;
        if (start == caret || start == 0 || end == source.Length ||
            (quoted && source[start - 1] != source[end]) ||
            !source.AsSpan(0, start).Contains("@{", StringComparison.Ordinal) ||
            !source.AsSpan(end).Contains('@') ||
            source.AsSpan(end + quoteWidth).TrimStart() is not ['=' or '}', ..])
        {
            return baseline;
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (PowerShellScriptParseService.ParseGuardedEditorSource(source, out var tokens, out var errors) is not { } script ||
            script.Find(node => node is StringConstantExpressionAst { Parent: HashtableAst } literal &&
                (quoted ? literal.StringConstantType is StringConstantType.SingleQuoted or StringConstantType.DoubleQuoted
                    : literal.StringConstantType == StringConstantType.BareWord) &&
                literal.Extent.StartOffset == start - quoteWidth && literal.Extent.EndOffset == end + quoteWidth &&
                source.AsSpan(start, end - start).SequenceEqual(literal.Value), searchNestedScriptBlocks: true)
                is not StringConstantExpressionAst { Parent: HashtableAst table } key ||
            !CommandSignatureContext.IsBareName(key.Value) ||
            FindSplatTarget(table) is not { } target)
        {
            return baseline;
        }

        // Prove the key and decline tables with computed keys or values.
        var keyPair = table.KeyValuePairs.FirstOrDefault(pair => ReferenceEquals(pair.Item1, key));
        var missingValue = keyPair is not null && IsRecoverableValue(source, table, keyPair.Item1, keyPair.Item2, errors);
        if (keyPair is null || errors.Length != 0 && !missingValue ||
            table.KeyValuePairs.Any(pair => pair.Item1 is not StringConstantExpressionAst name ||
                !IsLiteralName(name) || !CommandSignatureContext.IsBareName(name.Value) ||
                !(IsSimpleValue(pair.Item2) || missingValue && ReferenceEquals(pair, keyPair))))
        {
            return baseline;
        }

        var otherKeys = table.KeyValuePairs.Where(pair => !ReferenceEquals(pair.Item1, key))
            .Select(pair => ((StringConstantExpressionAst)pair.Item1).Value).ToArray();
        cancellationToken.ThrowIfCancellationRequested();
        string description;
        Parameter[][] sets;
        if (hasLiveCommand is not null && FindDraft(script, target, tokens, errors) is { } definition)
        {
            if (DraftFunctionSignature.Read(definition, cancellationToken, allowLiteralValidateSet: true) is not { } signature ||
                hasLiveCommand(definition.Name))
            {
                return baseline;
            }
            sets = ReadDeclaredSets(signature);
            description = $"Splat parameter of draft function {definition.Name}";
        }
        else
        {
            // Leave the SDK's existing bare, splat-only path alone.
            if ((!quoted && !target.HasNamedArguments) || target.Block is not { Unnamed: true, Parent: ScriptBlockAst scope } ||
                !ReferenceEquals(scope.EndBlock, target.Block) ||
                scope.Parent is not (null or FunctionDefinitionAst { IsFilter: false, IsWorkflow: false }) ||
                target.HasNamedArguments && FindStableScope(script, target.Command, EditorDraftScope.FindScopeNodes(script), tokens, errors) is null)
            {
                return baseline;
            }
            var drafts = script.FindAll(static node => node is FunctionDefinitionAst, searchNestedScriptBlocks: true)
                .Cast<FunctionDefinitionAst>().Select(CommandSignatureContext.UnqualifiedName).ToHashSet(Names);
            if (resolveLoaded(target.Name, name => drafts.Contains(name[(name.LastIndexOf('\\') + 1)..])) is not { } command)
            {
                return baseline;
            }
            sets = ReadStaticSets(command, cancellationToken);
            description = $"Splat parameter for {command.Name}";
        }

        var bound = new HashSet<string>(Names);
        foreach (var spelling in otherKeys)
        {
            if (FindExactParameter(sets, spelling) is not { } canonical || !bound.Add(canonical.Name))
            {
                return baseline;
            }
        }
        if (!TryReadNamedArguments(target, sets, out var explicitArguments))
        {
            return baseline;
        }
        // Explicit names override a splat entry, even when one spelling is an alias.
        bound.UnionWith(explicitArguments);

        var prefix = source[start..caret];
        return sets.Where(set => bound.All(name => set.Any(parameter => Names.Equals(parameter.Name, name))))
            .SelectMany(static set => set).Where(static parameter => !parameter.BindingOnly).Select(static parameter => parameter.Name)
            .Where(name => !bound.Contains(name) && name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) &&
                CommandSignatureContext.IsBareName(name))
            .Distinct(Names).Order(Names)
            .Select(name => new CompletionItem(name, name, description,
                start, end - start, CompletionKind.ParameterName)).ToArray();
    }

    private static FunctionDefinitionAst? FindDraft(ScriptBlockAst script, SplatTarget target, Token[] tokens, ParseError[] errors)
    {
        if (!CommandSignatureContext.IsBareName(target.Name) || target.Command.InvocationOperator != TokenKind.Unknown)
        {
            return null;
        }

        var nodes = EditorDraftScope.FindScopeNodes(script).ToArray();
        if (FindStableScope(script, target.Command, nodes, tokens, errors) is not { } scope)
        {
            return null;
        }

        var declarations = nodes.OfType<FunctionDefinitionAst>().Where(definition =>
            Names.Equals(CommandSignatureContext.UnqualifiedName(definition), target.Name) && scope.MayPrecede(definition)).Take(2).ToArray();
        return declarations is [var match] && scope.IsVerifiedDeclaration(match, CommandSignatureContext.GetFunctionNameToken(match, tokens))
            ? match : null;
    }

    private static EditorDraftScope? FindStableScope(ScriptBlockAst script, CommandAst command, IEnumerable<Ast> nodes,
        Token[] tokens, ParseError[] errors) =>
        EditorDraftScope.Find(script, command, nodes, tokens, errors) is { HasPrecedingDotInvocation: false } scope &&
        script.Find(node => scope.MayRunBeforeCall(node) && EditorDraftScope.ChangesCommandBindings(node),
            searchNestedScriptBlocks: true) is null ? scope : null;

    private static SplatTarget? FindSplatTarget(HashtableAst table, bool allowWorkspaceScript = false)
    {
        if (table.Parent is not CommandExpressionAst { Parent: AssignmentStatementAst assignment } value ||
            !ReferenceEquals(assignment.Right, value) || assignment.Operator != TokenKind.Equals ||
            assignment.Left is not VariableExpressionAst { VariablePath.IsUnqualified: true } variable ||
            !CommandSignatureContext.IsBareName(variable.VariablePath.UserPath) ||
            assignment.Parent is not NamedBlockAst { Traps: null or { Count: 0 }, Parent: ScriptBlockAst } block)
        {
            return null;
        }

        var index = block.Statements.IndexOf(assignment);
        if (index < 0 || index + 1 >= block.Statements.Count ||
            block.Statements[index + 1] is not PipelineAst { PipelineElements: [CommandAst command, ..] } ||
            command.InvocationOperator is not (TokenKind.Unknown or TokenKind.Ampersand) ||
            command.Redirections.Count != 0 ||
            ReadName(command.CommandElements[0], allowWorkspaceScript) is not { } name ||
            command.CommandElements.Skip(1).OfType<VariableExpressionAst>().Where(static item => item.Splatted).Take(2).ToArray()
                is not [VariableExpressionAst { VariablePath.IsUnqualified: true } splat] ||
            !Names.Equals(variable.VariablePath.UserPath, splat.VariablePath.UserPath) ||
            command.CommandElements.Skip(1).Any(element => !ReferenceEquals(element, splat) && !IsSupportedCallElement(element)))
        {
            return null;
        }

        // Only a single consumer, with no possible mutation or alternate use in
        // this body. Do not infer what an alias or function might do at runtime.
        return block.Find(node => node is VariableExpressionAst reference &&
                !ReferenceEquals(reference, variable) && !ReferenceEquals(reference, splat) &&
                Names.Equals(reference.VariablePath.UserPath[(reference.VariablePath.UserPath.LastIndexOf(':') + 1)..],
                    variable.VariablePath.UserPath), searchNestedScriptBlocks: true) is null
            ? new(block, command, name, splat) : null;

        static string? ReadName(CommandElementAst word, bool allowScript) => word switch
        {
            StringConstantExpressionAst literal when IsLiteralName(literal) &&
                (CommandSignatureContext.IsCommandName(literal.Value) || allowScript &&
                    literal.Value.EndsWith(".ps1", StringComparison.OrdinalIgnoreCase) &&
                    WorkspaceScriptInvocation.IsOrdinaryPathLiteral(literal)) => literal.Value,
            ExpandableStringExpressionAst path when allowScript &&
                DotSourcedDefinitionResolver.GetHelperRelativePath(path) is not null => path.Extent.Text,
            _ => null
        };
    }

    private static bool IsSupportedCallElement(CommandElementAst element)
    {
        if (element is not CommandParameterAst parameter)
        {
            return element is ExpressionAst value && IsArgumentValue(value);
        }
        var spelling = "-" + parameter.ParameterName;
        return CommandSignatureContext.IsBareName(parameter.ParameterName) && (parameter.Argument is { } attached
            ? parameter.Extent.Text.StartsWith(spelling + ":", StringComparison.Ordinal) && IsArgumentValue(attached)
            : parameter.Extent.Text == spelling);
    }

    private static bool IsArgumentValue(ExpressionAst value) => value is ArrayLiteralAst array
        ? array.Elements.All(IsScalarArgument) : IsScalarArgument(value);

    private static bool IsScalarArgument(ExpressionAst value) =>
        value is not StringConstantExpressionAst { StringConstantType: StringConstantType.BareWord, Value: "--" or "--%" } &&
        value is (ConstantExpressionAst or VariableExpressionAst { Splatted: false, VariablePath.IsUnqualified: true });

    private static Parameter? FindExactParameter(Parameter[][] sets, string spelling) => sets.SelectMany(static set => set)
        .Where(parameter => Names.Equals(parameter.Name, spelling) || parameter.Aliases.Contains(spelling, Names))
        .DistinctBy(static parameter => parameter.Name, Names).Take(2).ToArray() is [var match] ? match : null;

    private static bool TryReadNamedArguments(SplatTarget target, Parameter[][] sets, out HashSet<string> named)
    {
        named = new(Names);
        var elements = target.Command.CommandElements;
        for (var index = 1; index < elements.Count; index++)
        {
            if (ReferenceEquals(elements[index], target.Splat))
            {
                continue;
            }
            if (elements[index] is not CommandParameterAst parameter ||
                FindExactParameter(sets, parameter.ParameterName) is not { } canonical || !named.Add(canonical.Name))
            {
                return false;
            }

            if (parameter.Argument is null && !canonical.IsSwitch &&
                (++index == elements.Count || elements[index] is not ExpressionAst value || !IsArgumentValue(value)))
            {
                // Don't treat the splat itself, a switch's trailing value, or a positional argument as a value of a named flag.
                return false;
            }
        }
        return true;
    }

    private static bool IsLiteralName(StringConstantExpressionAst name) => name.StringConstantType switch
    {
        StringConstantType.BareWord => name.Extent.Text == name.Value,
        StringConstantType.SingleQuoted or StringConstantType.DoubleQuoted =>
            name.Extent.Text is { Length: >= 2 } text && text[0] is '\'' or '"' &&
            text[0] == text[^1] && text.AsSpan(1, text.Length - 2).SequenceEqual(name.Value),
        _ => false
    };

    private static bool IsSimpleValue(StatementAst value) =>
        value is PipelineAst { PipelineElements: [CommandExpressionAst
        {
            Redirections.Count: 0,
            Expression: ConstantExpressionAst or VariableExpressionAst { Splatted: false, VariablePath.IsUnqualified: true }
        }] };

    private static bool IsRecoverableValue(string source, HashtableAst table, ExpressionAst key, StatementAst value,
        ParseError[] errors)
    {
        // Only recover an unfinished final entry whose empty value the parser
        // identified. Later keys in a malformed table may be absent from its AST.
        if (errors is not [{ ErrorId: "MissingEqualsInHashLiteral" or "MissingStatementInHashLiteral" } error] ||
            value is not ErrorStatementAst)
        {
            return false;
        }

        var offset = error.Extent.StartOffset;
        if (offset != error.Extent.EndOffset || offset != value.Extent.StartOffset || offset != value.Extent.EndOffset ||
            offset < key.Extent.EndOffset || offset >= table.Extent.EndOffset ||
            !source.AsSpan(offset, table.Extent.EndOffset - offset).Trim().SequenceEqual("}"))
        {
            return false;
        }

        var intervening = source.AsSpan(key.Extent.EndOffset, offset - key.Extent.EndOffset).Trim();
        return error.ErrorId == "MissingEqualsInHashLiteral" ? intervening.IsEmpty : intervening.SequenceEqual("=");
    }

    private static Parameter[][] ReadStaticSets(CommandInfo command, CancellationToken cancellationToken)
    {
        if (command is CmdletInfo cmdlet && SignatureMetadataSafety.IsBuiltInCmdlet(cmdlet))
        {
            return cmdlet.ParameterSets.Select(set => set.Parameters.Where(static parameter => !parameter.IsDynamic)
                .Select(static parameter => new Parameter(parameter.Name, parameter.Aliases,
                    parameter.ParameterType == typeof(SwitchParameter))).ToArray()).ToArray();
        }

        // For loaded functions read declaration source, not SDK binding metadata:
        // it cannot instantiate attributes or execute dynamicparam.
        if (command is FunctionInfo { Definition.Length: <= 32_768 } function &&
            PowerShellScriptParseService.ParseGuardedEditorSource(function.Definition, out _, out var errors) is { } body &&
            errors.Length == 0 && DraftFunctionSignature.Read(body, inlineParameters: null, cancellationToken) is { } signature)
        {
            return ReadDeclaredSets(signature);
        }

        return [];
    }

    private static Parameter[][] ReadDeclaredSets(DraftFunctionSignature signature) => signature.Sets.Select(set =>
        set.Parameters.Select(parameter => new Parameter(parameter.Name, signature.Aliases[parameter.Name],
                signature.IsSwitchParameter(parameter.Name)))
            .Concat(signature.IsAdvanced ? CommonBindings.Where(parameter => Cmdlet.CommonParameters.Contains(parameter.Name)) : [])
            .ToArray()).ToArray();

    private static Parameter Common(string name, string alias, bool isSwitch = false) => new(name, [alias], isSwitch, BindingOnly: true);

    private static bool IsNameCharacter(char ch) => char.IsLetterOrDigit(ch) || ch is '_' or '-';

    private sealed record Parameter(string Name, IReadOnlyList<string> Aliases, bool IsSwitch, bool BindingOnly = false);
    private sealed record SplatTarget(NamedBlockAst Block, CommandAst Command, string Name, VariableExpressionAst Splat)
    {
        public bool HasNamedArguments => Command.CommandElements.Count > 2;
    }
}
