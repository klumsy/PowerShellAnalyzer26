using System.Management.Automation;
using System.Management.Automation.Language;
using Microsoft.PowerShell.Commands;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.PowerShell;

internal static partial class CalculatedPipelineCompletion
{
    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;

    public static CompletionItem[] CompleteIfMissing(string source, int caret, CompletionItem[] baseline,
        Func<string, Func<string, bool>, CommandInfo?> resolveLoaded, CancellationToken cancellationToken,
        Func<IReadOnlyList<StageBinding>, Func<string, bool>, VariablePath?, IDefinitionDiskWitness>? witness = null,
        Func<VariablePath, bool>? hasLiveVariable = null)
    {
        if (source.Length > 32_768 || caret <= 0 || caret > source.Length ||
            baseline.Any(item => item.Kind is not (CompletionKind.Property or CompletionKind.Method)) ||
            !source.AsSpan(0, caret).Contains('|'))
        {
            return baseline;
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (FindSlot(source, caret) is not { } slot ||
            baseline.Any(item => item.ReplacementIndex != slot.Start || item.ReplacementLength != slot.Length))
        {
            return baseline;
        }

        if (slot.Script.Find(node => node.Extent.StartOffset < slot.Start &&
                (node is CommandAst { InvocationOperator: TokenKind.Dot } || EditorDraftScope.ChangesCommandBindings(node)),
                searchNestedScriptBlocks: true) is not null) return baseline;

        var stages = new List<ShapeStage>();
        var use = FindShapeConsumer(slot.Target);
        string? consumerName = null;
        VariablePath? assignmentReceiver = null;
        if (use is not null)
        {
            if (HasExplicitInput(use.Command) || GetCommandName(use.Command) is not { } name ||
                use.Command.Parent is not PipelineAst { Background: false } pipeline) return baseline;
            var stage = pipeline.PipelineElements.IndexOf(use.Command);
            if (stage is < 1 or > 16) return baseline;

            consumerName = name;
            ReadWithInputPipeline(pipeline, stage - 1);
        }
        else if (FindResultReceiver(slot.Target) is { } access)
        {
            var receiver = UnwrapResultIndex(access.Expression);
            if (receiver is VariableExpressionAst variable && FindAssignedPipeline(access, variable, hasLiveVariable) is { } assignment)
            {
                assignmentReceiver = variable.VariablePath;
                ReadShapeStages(assignment, assignment.PipelineElements.Count - 1, stages, cancellationToken, fromAssignment: true);
            }
            else if (ResultPipeline(receiver) is { } expression)
                ReadWithInputPipeline(expression, expression.PipelineElements.Count - 1, access);
        }
        if (!stages.Any(item => item.Fields is not null)) return baseline;

        var canUseRecordMaps = !stages.Any(stage => stage.IsRecordMap) && use?.IsRecordMap != true ||
            SourceRecordOutput.UsesBuiltinRecordCasts(slot.Script);
        if (use?.IsRecordMap == true && !canUseRecordMaps) return baseline;

        var declarations = slot.Script.FindAll(static node => node is FunctionDefinitionAst, searchNestedScriptBlocks: true)
            .Cast<FunctionDefinitionAst>().Select(CommandSignatureContext.UnqualifiedName).ToHashSet(Names);
        bool IsDraftName(string name) => declarations.Contains(name[(name.LastIndexOf('\\') + 1)..]);

        var bindings = new List<StageBinding>();
        if (use is not null && consumerName is { } contextName)
        {
            if (resolveLoaded(contextName, IsDraftName) is not CmdletInfo consumer || !SupportsShapeConsumer(consumer.ImplementingType, use))
                return baseline;
            bindings.Add(new(contextName, consumer.ImplementingType));
        }

        foreach (var stageInfo in stages)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (resolveLoaded(stageInfo.Name, IsDraftName) is not CmdletInfo cmdlet) break;
            var type = cmdlet.ImplementingType;
            bindings.Add(new(stageInfo.Name, type));
            var establishesShape = stageInfo.IsRecordMap
                ? canUseRecordMaps && type == typeof(ForEachObjectCommand) : type == typeof(SelectObjectCommand);
            if (establishesShape && stageInfo.Fields is { } fields)
            {
                var nativeFields = baseline.Where(item => item.Kind == CompletionKind.Property).Select(item => item.ListItemText).ToHashSet(Names);
                var matching = fields.Where(field => field.Name.StartsWith(slot.Prefix, StringComparison.OrdinalIgnoreCase) &&
                    !nativeFields.Contains(field.Name)).ToArray();
                if (matching.Length == 0) return baseline;
                var proof = witness?.Invoke(bindings.ToArray(), IsDraftName, stageInfo.FromAssignment ? assignmentReceiver : null);
                var projected = matching.OrderBy(field => field.Name, Names).Select(field => new CompletionItem(
                    IsIdentifier(field.Name) && !slot.IsQuoted ? field.Name : $"'{CodeGeneration.EscapeSingleQuotedStringContent(field.Name)}'",
                    field.Name, stageInfo.IsRecordMap ? "Record field from ForEach-Object" :
                        field.IsCalculated ? "Calculated property from Select-Object" : "Projected property from Select-Object",
                    slot.Start, slot.Length, CompletionKind.Property) { SourceDiskWitness = proof });
                return [.. projected, .. baseline];
            }
            if (!IsPassThrough(type, stageInfo.Command)) break;
        }
        return baseline;

        void ReadWithInputPipeline(PipelineAst pipeline, int last, ExpressionAst? outerAccess = null)
        {
            if (ReadShapeStages(pipeline, last, stages, cancellationToken) &&
                pipeline.PipelineElements[0] is CommandExpressionAst { Redirections.Count: 0, Expression: VariableExpressionAst variable } &&
                FindAssignedPipeline(outerAccess ?? variable, variable, hasLiveVariable) is { } assignment)
            {
                assignmentReceiver = variable.VariablePath;
                ReadShapeStages(assignment, assignment.PipelineElements.Count - 1, stages, cancellationToken, fromAssignment: true);
            }
        }
    }

    private static bool ReadShapeStages(PipelineAst pipeline, int last, List<ShapeStage> stages, CancellationToken token,
        bool fromAssignment = false)
    {
        if (pipeline.Background || last is < 0 or > 16) return false;
        for (var index = last; index >= 1; index--)
        {
            token.ThrowIfCancellationRequested();
            if (stages.Count >= 16 || pipeline.PipelineElements[index] is not CommandAst command || GetCommandName(command) is not { } name)
                return false;
            var mapped = ReadRecordMap(command);
            var fields = mapped ?? ReadProjection(command);
            if (fields is null && SourceOutputCompletion.ReadTeeVariableArgument(command) is null && !CanPassThroughSyntax(command) &&
                !TryReadPropertySelectors(command, SortProperties, target: null)) return false;
            stages.Add(new(name, command, fields, fromAssignment, mapped is not null));
        }
        return true;
    }

    private static MemberExpressionAst? FindResultReceiver(StringConstantExpressionAst word) =>
        word.Parent is MemberExpressionAst { Static: false } member && member is not InvokeMemberExpressionAst &&
        ReferenceEquals(member.Member, word) && UnwrapResultIndex(member.Expression) is
            VariableExpressionAst or ParenExpressionAst or ArrayExpressionAst ? member : null;

    internal static ExpressionAst UnwrapResultIndex(ExpressionAst expression) => expression is
        IndexExpressionAst { Index: ConstantExpressionAst { Value: int and >= 0 } } index ? index.Target : expression;

    internal static PipelineAst? ResultPipeline(Ast expression) => expression switch
    {
        ParenExpressionAst { Pipeline: PipelineAst pipeline } => pipeline,
        ArrayExpressionAst { SubExpression: { Statements: [PipelineAst pipeline], Traps: null or { Count: 0 } } } => pipeline,
        _ => null
    };

    internal static PipelineAst? FindAssignedPipeline(Ast access, VariableExpressionAst receiver, Func<VariablePath, bool>? hasLiveVariable)
        => FindPriorAssignment(access, receiver, hasLiveVariable) is { } assignment ? AssignedPipeline(assignment) : null;

    internal static PipelineAst? AssignedPipeline(AssignmentStatementAst assignment) => assignment.Right switch
    {
        PipelineAst { PipelineElements: [CommandExpressionAst { Redirections.Count: 0, Expression: var initializer }] }
            => ResultPipeline(initializer),
        PipelineAst pipeline => pipeline,
        CommandExpressionAst { Redirections.Count: 0, Expression: var initializer } => ResultPipeline(initializer),
        _ => null
    };

    internal static AssignmentStatementAst? FindPriorAssignment(Ast access, VariableExpressionAst receiver,
        Func<VariablePath, bool>? hasLiveVariable, Func<StatementAst, bool>? allowsIntermediate = null)
    {
        if (FindUnboundReceiverScope(access, receiver, hasLiveVariable) is not { } scope) return null;
        var name = receiver.VariablePath.UserPath;

        for (var index = scope.Index - 1; index >= 0 && scope.Index - index <= 16; index--)
        {
            var statement = scope.Block.Statements[index];
            if (statement is AssignmentStatementAst { Operator: TokenKind.Equals, Left: VariableExpressionAst target } assigned &&
                SameVariableName(target, name))
            {
                return target.VariablePath.IsUnqualified ? assigned : null;
            }

            // An intervening call, control flow or member write can change the receiver or its field set.
            if (statement is not FunctionDefinitionAst { IsWorkflow: false } && !WorkspaceModuleExports.IsLiteralInitializer(statement) &&
                allowsIntermediate?.Invoke(statement) != true)
                return null;
        }
        return null;
    }

    internal static (NamedBlockAst Block, int Index)? FindUnboundReceiverScope(Ast access, VariableExpressionAst receiver,
        Func<VariablePath, bool>? hasLiveVariable)
    {
        if (!receiver.VariablePath.IsUnqualified || receiver.Splatted || hasLiveVariable is null || hasLiveVariable(receiver.VariablePath) ||
            DraftMethodReceiver.FindBody(access) is not { } scope || scope.Scope.DynamicParamBlock is not null ||
            scope.Scope.BeginBlock is not null || scope.Scope.ProcessBlock is not null || scope.Scope.CleanBlock is not null)
            return null;

        var name = receiver.VariablePath.UserPath;
        var parameters = scope.Scope.ParamBlock?.Parameters ?? scope.Function?.Parameters;
        if (parameters?.Any(parameter => SameVariableName(parameter.Name, name)) == true || scope.Scope.Find(node =>
                node is ConvertExpressionAst { Child: VariableExpressionAst variable, Parent: AssignmentStatementAst assignment } cast &&
                ReferenceEquals(assignment.Left, cast) && SameVariableName(variable, name), searchNestedScriptBlocks: false) is not null)
            return null;
        return (scope.Block, scope.Index);
    }

    internal static bool SameVariableName(VariableExpressionAst variable, string name) =>
        variable.VariablePath.UserPath.AsSpan()[(variable.VariablePath.UserPath.LastIndexOf(':') + 1)..]
            .Equals(name, StringComparison.OrdinalIgnoreCase);

    private static ShapeSlot? FindSlot(string source, int caret)
    {
        if (PowerShellScriptParseService.ParseGuardedEditorSource(source, out _, out var errors) is { } script && errors.Length == 0 &&
            script.FindAll(node => node is StringConstantExpressionAst word && word.Extent.StartOffset < caret && caret <= word.Extent.EndOffset,
                searchNestedScriptBlocks: true).OfType<StringConstantExpressionAst>()
                .FirstOrDefault(word => FindShapeConsumer(word) is not null || FindResultReceiver(word) is not null) is { } target)
        {
            var start = target.Extent.StartOffset;
            var end = target.Extent.EndOffset;
            if (target.StringConstantType == StringConstantType.BareWord && target.Extent.Text == target.Value && IsIdentifier(target.Value))
                return new(script, target, source[start..caret], start, end - start, false);
            if (target.StringConstantType == StringConstantType.SingleQuoted && source[start] == '\'' && source[end - 1] == '\'')
                return new(script, target, source[(start + 1)..Math.Min(caret, end - 1)].Replace("''", "'", StringComparison.Ordinal), start, end - start, true);
            if (target.StringConstantType == StringConstantType.DoubleQuoted && source[start] == '"' && source[end - 1] == '"' &&
                !source.AsSpan(start, end - start).Contains('`'))
                return new(script, target, source[(start + 1)..Math.Min(caret, end - 1)].Replace("\"\"", "\"", StringComparison.Ordinal), start, end - start, true);
            return null;
        }

        if (source[caret - 1] is not ('.' or ':' or ' ' or '\t') ||
            caret < source.Length && (char.IsLetterOrDigit(source[caret]) || source[caret] is '_' or '\'' or '"')) return null;
        const string placeholder = "PsaPipelinePropertySlot";
        var probe = source.Insert(caret, placeholder);
        if (PowerShellScriptParseService.ParseGuardedEditorSource(probe, out _, out errors) is not { } parsed || errors.Length != 0 ||
            parsed.Find(node => node is StringConstantExpressionAst { Value: placeholder } word && word.Extent.StartOffset == caret &&
                word.Extent.EndOffset == caret + placeholder.Length, searchNestedScriptBlocks: true) is not StringConstantExpressionAst synthetic)
            return null;
        return new(parsed, synthetic, string.Empty, caret, 0, false);
    }

    internal static Consumer? FindShapeConsumer(StringConstantExpressionAst target)
    {
        if (FindConsumer(target) is { } simple)
            return simple.IsMember ? simple : simple with { SelectorExpression = FindCalculatedPropertyUse(target, false)?.SelectorExpression };
        var calculated = FindCalculatedPropertyUse(target, false);
        var argument = target.Parent is ArrayLiteralAst array ? (ExpressionAst)array : target;
        var command = argument.Parent switch
        {
            CommandAst direct => direct,
            CommandParameterAst { Parent: CommandAst attached } => attached,
            _ => null
        };
        if (command is null || command.CommandElements.OfType<VariableExpressionAst>().Any(variable => variable.Splatted)) return calculated;
        if (argument.Parent is CommandParameterAst parameter)
            return new(command, parameter.ParameterName, false, SelectorExpression: calculated?.SelectorExpression);
        var index = command.CommandElements.IndexOf(argument);
        if (index == 1) return new(command, null, false, SelectorExpression: calculated?.SelectorExpression);
        return index > 1 && command.CommandElements[index - 1] is CommandParameterAst { Argument: null } named
            ? new(command, named.ParameterName, false, SelectorExpression: calculated?.SelectorExpression) : calculated;
    }

    internal static Consumer? FindConsumer(StringConstantExpressionAst target)
    {
        if (target.Parent is MemberExpressionAst { Static: false, Expression: VariableExpressionAst variable } member &&
            member is not InvokeMemberExpressionAst && ReferenceEquals(member.Member, target) &&
            variable.VariablePath.IsUnqualified && (Names.Equals(variable.VariablePath.UserPath, "_") ||
                Names.Equals(variable.VariablePath.UserPath, "PSItem")))
            return FindPipelineItemUse(variable, member);

        return FindArgumentUse(target, isMember: false);
    }

    internal static Consumer? FindPipelineItemUse(VariableExpressionAst variable, ExpressionAst access, bool namedVariable = false)
    {
        if (!namedVariable && !IsPipelineItem(variable)) return null;
        if (!namedVariable && FindParallelItemUse(access) is { } parallel) return parallel;
        var tracked = namedVariable ? variable.VariablePath.UserPath : null;

        // Recognize the whole callback, not just the branch containing the caret.
        // A sibling expression may mutate the item before this property is read.
        for (Ast? parent = access.Parent, child = access; parent is not null && parent is not ScriptBlockAst;
             child = parent, parent = parent.Parent)
        {
            if (parent is not CommandExpressionAst { Redirections.Count: 0, Parent: PipelineAst
                { Background: false, PipelineElements.Count: 1 } pipeline }) continue;
            if (FindSingleBodyArgument(pipeline) is { } callback && child is ExpressionAst body && IsPassiveExpression(body, 0, tracked))
            {
                if (namedVariable) return FindArgumentUse(callback, isMember: true);
                var calculated = FindCalculatedPropertyUse(callback, true);
                var known = FindArgumentUse(callback, isMember: true) ?? FindSortKeyUse(callback);
                return known is null ? calculated : known with { SelectorExpression = calculated?.SelectorExpression };
            }
        }

        // Map initializers need a separate check of all preceding keys and values.
        var clause = access.Parent is BinaryExpressionAst comparison &&
            ReferenceEquals(comparison.Left, access) && comparison.Right is ConstantExpressionAst
            ? comparison.Parent : access.Parent;
        if (clause is not CommandExpressionAst { Redirections.Count: 0, Parent: PipelineAst
            { Background: false, PipelineElements.Count: 1 } bodyPipeline }) return null;
        var value = bodyPipeline;
        for (var depth = 0; depth < 8; depth++)
        {
            if (value.Parent is not HashtableAst table || !IsVerifiedMapInput(table, value, tracked)) break;
            var record = table.Parent is ConvertExpressionAst cast ? cast : (ExpressionAst)table;
            if (record is ConvertExpressionAst conversion &&
                !Names.Equals(conversion.Type.TypeName.FullName, "pscustomobject") &&
                !Names.Equals(conversion.Type.TypeName.FullName, "ordered")) break;
            if (record.Parent is not CommandExpressionAst { Redirections.Count: 0, Parent: PipelineAst
                { Background: false, PipelineElements: [CommandExpressionAst] } recordPipeline }) break;
            if (FindSingleBodyArgument(recordPipeline) is { } mapArgument &&
                FindArgumentUse(mapArgument, isMember: true) is { } use &&
                ReferenceEquals(ReadRecordMapTable(use.Command), table))
                return use with { IsRecordMap = true };
            value = recordPipeline;
        }

        return null;
    }

    private static ScriptBlockExpressionAst? FindSingleBodyArgument(PipelineAst pipeline) => pipeline.Parent is NamedBlockAst
    {
        Unnamed: true, Traps: null or { Count: 0 }, Statements: [_],
        Parent: ScriptBlockAst
        {
            ParamBlock: null, BeginBlock: null, ProcessBlock: null, DynamicParamBlock: null, CleanBlock: null,
            UsingStatements.Count: 0, Attributes.Count: 0, Parent: ScriptBlockExpressionAst argument
        } scriptBlock
    } block && ReferenceEquals(scriptBlock.EndBlock, block) ? argument : null;

    private static Consumer? FindArgumentUse(ExpressionAst expression, bool isMember)
    {
        var command = expression.Parent switch
        {
            CommandAst direct => direct,
            CommandParameterAst { Parent: CommandAst attached } => attached,
            _ => null
        };
        return command is not null && ReadSingleArgument(command) is { } argument && ReferenceEquals(argument.Value, expression)
            ? new Consumer(command, argument.Parameter, isMember) : null;
    }

    private static Consumer? FindSortKeyUse(ScriptBlockExpressionAst callback)
    {
        var argument = callback.Parent is ArrayLiteralAst array ? (ExpressionAst)array : callback;
        var command = argument.Parent switch
        {
            CommandAst direct => direct,
            CommandParameterAst { Parent: CommandAst attached } => attached,
            _ => null
        };
        if (command is null || !CanPassThroughSyntax(command)) return null;

        ExpressionAst? keys = null;
        var seen = new HashSet<string>(Names);
        var elements = command.CommandElements;
        for (var index = 1; index < elements.Count; index++)
        {
            if (elements[index] is not CommandParameterAst parameter)
            {
                if (keys is not null || elements[index] is not ExpressionAst positional) return null;
                keys = positional;
                continue;
            }
            if (!seen.Add(parameter.ParameterName)) return null;
            if (Names.Equals(parameter.ParameterName, "Property"))
            {
                if (keys is not null) return null;
                keys = parameter.Argument ?? (++index < elements.Count ? elements[index] as ExpressionAst : null);
                if (keys is null) return null;
            }
            else if (parameter.Argument is not null || parameter.ParameterName.ToUpperInvariant() is not
                     ("DESCENDING" or "STABLE" or "UNIQUE" or "CASESENSITIVE")) return null;
        }

        return ReferenceEquals(keys, argument) ? new(command, "Property", IsMember: true, IsSortKey: true) : null;
    }

    private static string? GetCommandName(CommandAst command) =>
        command.InvocationOperator is TokenKind.Unknown or TokenKind.Ampersand && command.Redirections.Count == 0 &&
        command.CommandElements[0] is StringConstantExpressionAst &&
        command.GetCommandName() is { } name && CommandSignatureContext.IsCommandName(name) ? name : null;

    private static Argument? ReadSingleArgument(CommandAst command) => command.CommandElements switch
    {
        [_, CommandParameterAst { Argument: { } value } parameter] => new(parameter.ParameterName, value),
        [_, CommandParameterAst { Argument: null } parameter, ExpressionAst value] => new(parameter.ParameterName, value),
        [_, ExpressionAst value] => new(null, value),
        _ => null
    };

    internal static bool SupportsConsumer(Type type, Consumer use)
    {
        if (use.IsMember)
        {
            if (use.IsSortKey) return type == typeof(SortObjectCommand);
            return (!use.IsRecordMap && type == typeof(WhereObjectCommand) && (use.Parameter is null || Names.Equals(use.Parameter, "FilterScript"))) ||
                (!use.IsRecordMap && type == typeof(SortObjectCommand) && (use.Parameter is null || Names.Equals(use.Parameter, "Property"))) ||
                (type == typeof(ForEachObjectCommand) && (use.Parameter is null || Names.Equals(use.Parameter, "Process") ||
                    Names.Equals(use.Parameter, "Parallel")));
        }

        return (Names.Equals(use.Parameter, "Property") && (type == typeof(SortObjectCommand) ||
                type == typeof(GroupObjectCommand) || type == typeof(WhereObjectCommand) || type == typeof(MeasureObjectCommand))) ||
            (Names.Equals(use.Parameter, "ExpandProperty") && type == typeof(SelectObjectCommand)) ||
            (Names.Equals(use.Parameter, "MemberName") && type == typeof(ForEachObjectCommand));
    }

    internal static bool SupportsShapeConsumer(Type type, Consumer use) => SupportsCalculatedProperty(type, use) ||
        !use.IsSelectorOnly && (SupportsConsumer(type, use) || !use.IsMember &&
            ((use.Parameter is null || Names.Equals(use.Parameter, "Property")) && (type == typeof(SelectObjectCommand) ||
                type == typeof(SortObjectCommand) || type == typeof(GroupObjectCommand) || type == typeof(WhereObjectCommand) ||
                type == typeof(MeasureObjectCommand)) || use.Parameter is null && type == typeof(ForEachObjectCommand)));

    private static ProjectedField[]? ReadProjection(CommandAst command)
    {
        if (!TryReadSelectArguments(command, out var arguments) ||
            arguments is not { Properties: { } properties, Exclude: null, Expand: null }) return null;

        var names = new HashSet<string>(Names);
        var fields = new List<ProjectedField>();
        IEnumerable<ExpressionAst> selectors = properties is ArrayLiteralAst array ? array.Elements : [properties];
        foreach (var selector in selectors)
        {
            var name = selector switch
            {
                HashtableAst table => ReadCalculatedSelector(table)?.Name,
                StringConstantExpressionAst literal => literal.Value,
                _ => null
            };
            if (string.IsNullOrWhiteSpace(name) || name.Any(char.IsControl) || name.IndexOfAny(['*', '?', '[', ']']) >= 0 ||
                !names.Add(name))
            {
                return null;
            }
            fields.Add(new(name, selector is HashtableAst));
        }
        return fields.ToArray();
    }

    internal static HashtableAst? ReadRecordMapTable(CommandAst command)
    {
        if (ReadSingleArgument(command) is not { Value: ScriptBlockExpressionAst argument } binding ||
            binding.Parameter is not null && !Names.Equals(binding.Parameter, "Process") ||
            argument.ScriptBlock.EndBlock?.Statements is not [PipelineAst
            {
                Background: false, PipelineElements: [CommandExpressionAst { Redirections.Count: 0, Expression: ConvertExpressionAst
                    { Child: HashtableAst { KeyValuePairs.Count: > 0 and <= 128 } table } record }]
            } body] || !ReferenceEquals(FindSingleBodyArgument(body), argument) ||
            !Names.Equals(record.Type.TypeName.FullName, "pscustomobject")) return null;
        var names = new HashSet<string>(Names);
        foreach (var (key, _) in table.KeyValuePairs)
            if (key is not StringConstantExpressionAst literal || !SourceRecordOutput.IsStoredFieldName(literal.Value) ||
                !names.Add(literal.Value)) return null;
        return table;
    }

    internal static (ExpressionAst Access, bool IsMemberName, bool IsParallel)? ReadForEachProjection(CommandAst command)
    {
        var binding = ReadSingleArgument(command);
        if (binding is { Value: StringConstantExpressionAst name } &&
            (binding.Parameter is null || Names.Equals(binding.Parameter, "MemberName")) &&
            SourceRecordOutput.IsStoredFieldName(name.Value) && !WildcardPattern.ContainsWildcardCharacters(name.Value))
            return (name, true, false);
        if (binding is { Value: ScriptBlockExpressionAst argument } &&
            (binding.Parameter is null || Names.Equals(binding.Parameter, "Process")) && ReadSingleCallbackExpression(argument) is { } access)
            return (access, false, false);
        if (ReadParallelCallback(command) is { IsJob: false } parallel &&
            ReadSingleCallbackExpression(parallel.Body) is { } projection)
            return (projection, false, true);
        return null;
    }

    internal static ExpressionAst? ReadSingleCallbackExpression(ScriptBlockExpressionAst argument) =>
        argument.ScriptBlock.EndBlock?.Statements is [PipelineAst
        {
            Background: false, PipelineElements: [CommandExpressionAst { Redirections.Count: 0, Expression: var body }]
        } pipeline] && ReferenceEquals(FindSingleBodyArgument(pipeline), argument) ? body : null;

    internal static bool IsPassiveCollectionCallback(ExpressionAst body) =>
        body is VariableExpressionAst variable && SourceRecordOutput.IsPipelineItem(variable) || IsPassiveExpression(body, 0);

    private static ProjectedField[]? ReadRecordMap(CommandAst command) =>
        ReadRecordMapTable(command)?.KeyValuePairs.Select(pair => new ProjectedField(((StringConstantExpressionAst)pair.Item1).Value, false)).ToArray();

    private static bool IsVerifiedMapInput(HashtableAst table, PipelineAst value, string? tracked = null)
    {
        // Earlier initializers must be passive. A named capture can be reused for multiple
        // downstream rows, so its later initializers must not rebind it for the next row either.
        var found = false;
        foreach (var (key, field) in table.KeyValuePairs)
        {
            if (key is not StringConstantExpressionAst literal || !SourceRecordOutput.IsStoredFieldName(literal.Value)) return false;
            if (ReferenceEquals(field, value))
            {
                if (tracked is null) return true;
                found = true;
            }
            if (field is not PipelineAst { Background: false, PipelineElements:
                [CommandExpressionAst { Redirections.Count: 0, Expression: var expression }] } ||
                !IsPassiveExpression(expression, 0, tracked) && !SourceRecordOutput.IsInertLiteral(expression))
                return false;
        }
        return found;
    }

    internal static bool TryReadSelectArguments(CommandAst command, out SelectArguments arguments, CommandParameterAst? capture = null)
    {
        arguments = default;
        ExpressionAst? properties = null, exclude = null, expand = null;
        int? first = null, last = null, skipLast = null;
        var skip = 0;
        int[]? include = null, excludeIndexes = null;
        var elements = command.CommandElements;
        var seen = new HashSet<string>(Names);
        for (var index = 1; index < elements.Count; index++)
        {
            if (elements[index] is not CommandParameterAst parameter)
            {
                if (properties is not null || elements[index] is not ExpressionAst candidate ||
                    candidate is VariableExpressionAst { Splatted: true }) return false;
                properties = candidate;
                continue;
            }

            if (!seen.Add(parameter.ParameterName)) return false;
            var name = parameter.ParameterName.ToUpperInvariant();
            if (name is "UNIQUE" or "WAIT" or "CASEINSENSITIVE")
            {
                if (parameter.Argument is not null) return false;
                continue;
            }
            if (!ReferenceEquals(parameter, capture) &&
                name is not ("PROPERTY" or "EXCLUDEPROPERTY" or "EXPANDPROPERTY" or "FIRST" or "LAST" or "SKIP" or "SKIPLAST" or
                    "INDEX" or "SKIPINDEX")) return false;
            var value = parameter.Argument;
            if (value is null)
            {
                if (++index >= elements.Count || elements[index] is CommandParameterAst || elements[index] is not ExpressionAst expression) return false;
                value = expression;
            }
            if (ReferenceEquals(parameter, capture))
            {
                if (SourceOutputCompletion.ReadCaptureVariableName(value) is null) return false;
                continue;
            }
            switch (name)
            {
                case "PROPERTY" when properties is null: properties = value; break;
                case "PROPERTY": return false;
                case "EXCLUDEPROPERTY": exclude = value; break;
                case "EXPANDPROPERTY": expand = value; break;
                case "INDEX" or "SKIPINDEX":
                    if (ReadSelectIndexes(value) is not { } indexes) return false;
                    if (name == "INDEX") include = indexes;
                    else excludeIndexes = indexes;
                    break;
                default:
                    if (value is not ConstantExpressionAst { Value: int and >= 0 and var count }) return false;
                    switch (name)
                    {
                        case "FIRST": first = count; break;
                        case "LAST": last = count; break;
                        case "SKIP": skip = count; break;
                        case "SKIPLAST": skipLast = count; break;
                    }
                    break;
            }
        }
        if (skipLast is not null && (first is not null || last is not null || seen.Contains("Wait"))) return false;
        if ((include is not null || excludeIndexes is not null) &&
            (include is not null && excludeIndexes is not null || excludeIndexes is not null && seen.Contains("Wait") ||
                properties is not null || exclude is not null || expand is not null || first is not null || last is not null ||
                seen.Contains("Skip") || skipLast is not null)) return false;
        arguments = new(properties, exclude, expand,
            new(first, last, skip, skipLast ?? 0, include, excludeIndexes, seen.Contains("Unique"), seen.Contains("Wait")));
        return true;
    }

    internal static bool IsPassThrough(Type type, CommandAst command) => type == typeof(SelectObjectCommand)
        ? TryReadSelectArguments(command, out var arguments) && arguments is { Properties: null, Exclude: null, Expand: null }
        : type == typeof(TeeObjectCommand) && SourceOutputCompletion.ReadTeeVariableArgument(command) is not null ||
            type == typeof(WhereObjectCommand) && CanPassThroughSyntax(command) ||
            type == typeof(SortObjectCommand) && (CanPassThroughSyntax(command) ||
                TryReadPropertySelectors(command, SortProperties, target: null));

    internal static bool IsCaptureBridge(Type type, CommandAst command, bool storedList)
    {
        if (type == typeof(SelectObjectCommand))
            return TryReadSelectArguments(command, out var select) && (!storedList || !select.Rows.CanStopUpstream) &&
                (select.Properties is null or StringConstantExpressionAst ||
                    select.Properties is ArrayLiteralAst list && list.Elements.All(item => item is StringConstantExpressionAst)) &&
                (select.Exclude is null or StringConstantExpressionAst ||
                    select.Exclude is ArrayLiteralAst exclusions && exclusions.Elements.All(item => item is StringConstantExpressionAst)) &&
                (select.Expand is null || select.Expand is StringConstantExpressionAst && select.Properties is null);
        if (type == typeof(WhereObjectCommand))
            return ReadSingleArgument(command) is { Value: ScriptBlockExpressionAst body } filter &&
                (filter.Parameter is null || Names.Equals(filter.Parameter, "FilterScript")) && IsPassiveStageArgument(body);
        return type == typeof(SortObjectCommand) && TryReadPropertySelectors(command, SortProperties, target: null);
    }

    private static bool CanPassThroughSyntax(CommandAst command) => !HasExplicitInput(command) && command.CommandElements.Skip(1).All(element => element switch
    {
        CommandParameterAst parameter => parameter.Argument is null || IsPassiveStageArgument(parameter.Argument),
        ExpressionAst value => IsPassiveStageArgument(value),
        _ => false
    });

    // An explicit InputObject, including an abbreviation, may replace the pipeline input.
    internal static bool HasExplicitInput(CommandAst command) => command.CommandElements.OfType<CommandParameterAst>()
        .Any(parameter => "InputObject".StartsWith(parameter.ParameterName, StringComparison.OrdinalIgnoreCase));

    private static bool IsPassiveStageArgument(ExpressionAst value, int depth = 0) => depth < 12 && (value switch
    {
        ScriptBlockExpressionAst { ScriptBlock: { ParamBlock: null, BeginBlock: null, ProcessBlock: null, DynamicParamBlock: null,
            CleanBlock: null, UsingStatements.Count: 0, Attributes.Count: 0,
            EndBlock: { Unnamed: true, Traps: null or { Count: 0 }, Statements: [var statement] } } } =>
            statement is PipelineAst { Background: false, PipelineElements: [CommandExpressionAst { Redirections.Count: 0, Expression: var body }] } &&
            IsPassiveExpression(body, 0),
        ArrayLiteralAst { Elements.Count: <= 16 } array => array.Elements.All(item => IsPassiveStageArgument(item, depth + 1)),
        _ => IsPassiveExpression(value, 0)
    });

    private static bool IsPassiveExpression(ExpressionAst expression, int depth, string? tracked = null) => depth < 12 && (expression switch
    {
        ConstantExpressionAst => true,
        VariableExpressionAst { Splatted: false, VariablePath.IsUnqualified: true } variable =>
            Names.Equals(variable.VariablePath.UserPath, "true") || Names.Equals(variable.VariablePath.UserPath, "false") ||
            Names.Equals(variable.VariablePath.UserPath, "null") || tracked is not null && Names.Equals(variable.VariablePath.UserPath, tracked),
        MemberExpressionAst or IndexExpressionAst => IsPipelineItemPath(expression, depth, tracked),
        UnaryExpressionAst { TokenKind: TokenKind.Not or TokenKind.Exclaim } unary => IsPassiveExpression(unary.Child, depth + 1, tracked),
        BinaryExpressionAst binary => IsPassiveExpression(binary.Left, depth + 1, tracked) && IsPassiveExpression(binary.Right, depth + 1, tracked),
        ArrayLiteralAst array => array.Elements.All(value => IsPassiveExpression(value, depth + 1, tracked)),
        ParenExpressionAst { Pipeline: PipelineAst { Background: false,
            PipelineElements: [CommandExpressionAst { Redirections.Count: 0, Expression: var inner }] } } => IsPassiveExpression(inner, depth + 1, tracked),
        _ => false
    });

    private static bool IsPipelineItemPath(ExpressionAst expression, int depth, string? tracked = null) => depth < 12 && (expression switch
    {
        VariableExpressionAst item => IsPipelineItem(item) || tracked is not null && !item.Splatted && item.VariablePath.IsUnqualified &&
            Names.Equals(item.VariablePath.UserPath, tracked),
        MemberExpressionAst { Static: false, Member: StringConstantExpressionAst } field when field is not InvokeMemberExpressionAst =>
            IsPipelineItemPath(field.Expression, depth + 1, tracked),
        IndexExpressionAst { Index: StringConstantExpressionAst or ConstantExpressionAst { Value: int and >= 0 } } index =>
            IsPipelineItemPath(index.Target, depth + 1, tracked),
        _ => false
    });

    private static bool IsPipelineItem(VariableExpressionAst item) => item.VariablePath.IsUnqualified && !item.Splatted &&
        (Names.Equals(item.VariablePath.UserPath, "_") || Names.Equals(item.VariablePath.UserPath, "PSItem"));

    internal static (string Name, ExpressionAst Expression)? ReadCalculatedSelector(HashtableAst table)
    {
        // Bind only documented full or conventional single-letter keys.
        string? label = null;
        ExpressionAst? expression = null;
        if (table.KeyValuePairs.Count != 2)
        {
            return null;
        }
        foreach (var (key, value) in table.KeyValuePairs)
        {
            if (key is not StringConstantExpressionAst spelling ||
                value is not PipelineAst { PipelineElements: [CommandExpressionAst { Redirections.Count: 0 } item] })
            {
                return null;
            }
            switch (spelling.Value.ToUpperInvariant())
            {
                case "N" or "NAME" or "L" or "LABEL" when label is null && item.Expression is StringConstantExpressionAst name:
                    label = name.Value;
                    break;
                case "E" or "EXPRESSION" when expression is null && item.Expression is ScriptBlockExpressionAst or StringConstantExpressionAst:
                    expression = item.Expression;
                    break;
                default:
                    return null;
            }
        }
        return expression is null || label is null ? null : (label, expression);
    }

    internal static bool IsIdentifier(string value) =>
        value.Length > 0 && (char.IsLetter(value[0]) || value[0] == '_') &&
        value.All(static ch => char.IsLetterOrDigit(ch) || ch == '_');

    internal sealed record Consumer(CommandAst Command, string? Parameter, bool IsMember, bool IsRecordMap = false,
        bool IsSortKey = false, ExpressionAst? SelectorExpression = null, CommandParameterAst? EmptySelector = null,
        bool IsSelectorOnly = false);
    internal sealed record StageBinding(string Name, Type ImplementingType);
    internal readonly record struct SelectArguments(ExpressionAst? Properties, ExpressionAst? Exclude, ExpressionAst? Expand, SelectRows Rows);
    private sealed record ShapeSlot(ScriptBlockAst Script, StringConstantExpressionAst Target, string Prefix, int Start, int Length, bool IsQuoted);
    private sealed record ProjectedField(string Name, bool IsCalculated);
    private sealed record ShapeStage(string Name, CommandAst Command, ProjectedField[]? Fields, bool FromAssignment, bool IsRecordMap);
    private sealed record Argument(string? Parameter, ExpressionAst Value);
}
