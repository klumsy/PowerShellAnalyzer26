using System.Management.Automation;
using System.Management.Automation.Language;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.PowerShell;

internal static class SourceOutputCompletion
{
    private const string EmptyMember = "PsaSourceOutputMember";
    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;

    internal static CompletionItem[]? TryComplete(string source, int caret, WorkspaceCompletionRequest? request, bool editor,
        Func<WorkspaceCompletionRequest, VariablePath?, Declaration?> resolve, Func<VariablePath, bool> hasLiveVariable,
        Func<string, VariablePath?, IDefinitionDiskWitness?> witnessDraftBinding,
        Func<CompletionItem[]> readNative,
        Func<string, Func<string, bool>, CommandInfo?> findConsumer, Func<string, int, CompletionItem[]> complete,
        Func<IDefinitionDiskWitness, string, Type, IDefinitionDiskWitness> watchConsumer,
        CancellationToken token)
    {
        var original = request?.Caller.Text ?? source;
        var mightBeLocal = original.Contains("pscustomobject", StringComparison.OrdinalIgnoreCase) ||
            editor && original.Contains("OutputType", StringComparison.OrdinalIgnoreCase);
        var mightBeExternal = request is not null && (WorkspaceScriptInvocation.MightCallScript(original) ||
            PowerShellScriptParseService.MightImportWorkspaceModule(original) ||
            original.Contains("PSScriptRoot", StringComparison.OrdinalIgnoreCase));
        if (original.Length > 65_536 || caret <= 0 || caret > original.Length ||
            !mightBeLocal && !mightBeExternal ||
            !original.AsSpan(0, caret).ContainsAny('.', '|'))
            return null;

        var preamble = WorkspaceModuleCompletion.MaskWorkspacePreamble(original);
        var text = preamble?.Text ?? original;
        token.ThrowIfCancellationRequested();
        var script = PowerShellScriptParseService.ParseGuardedEditorSource(text, out var tokens, out var errors);
        var inserted = errors is [{ ErrorId: "MissingPropertyName", Extent: { } missing }] &&
            missing.StartOffset == caret && missing.EndOffset == caret;
        if (inserted)
        {
            // The binding proof needs a complete AST. The placeholder is strictly after the producer.
            text = text.Insert(caret, EmptyMember);
            original = original.Insert(caret, EmptyMember);
            script = PowerShellScriptParseService.ParseGuardedEditorSource(text, out tokens, out errors);
        }
        if (script is null || errors.Length != 0 ||
            (FindMember(script, text, caret, inserted, hasLiveVariable) ?? FindProperty(script, text, caret, hasLiveVariable)) is not { } slot ||
            slot.Producer is not { InvocationOperator: TokenKind.Unknown or TokenKind.Ampersand, Redirections.Count: 0,
                CommandElements: [var name, ..] } ||
            name.Extent.EndOffset > slot.Start || EditorDraftScope.HasUncertainParameters(slot.Producer))
            return null;

        var declaration = mightBeLocal && preamble is null
            && slot.Producer.InvocationOperator == TokenKind.Unknown && name is StringConstantExpressionAst { StringConstantType: StringConstantType.BareWord } bare
            ? ReadDraftDeclaration(script, slot, bare, tokens, errors, witnessDraftBinding, editor, token) : null;
        // Existing SDK inference (and custom completion) wins for same-buffer declarations.
        var local = declaration is not null;
        if (declaration?.Shape is Shape.Clr && readNative().Length > 0) return null;
        if (declaration is null && mightBeExternal && request is not null)
            declaration = resolve(request with { Caller = request.Caller with { Text = original }, CaretOffset = name.Extent.StartOffset }, slot.Receiver);
        if (declaration is null) return null;
        var witness = declaration.Witness;
        foreach (var stage in slot.Stages)
        {
            if (stage.InvocationOperator != TokenKind.Unknown || stage.Redirections.Count != 0 ||
                stage.GetCommandName() is not { } nameOfStage ||
                findConsumer(nameOfStage, IsSourceCommand) is not CmdletInfo stock ||
                !CalculatedPipelineCompletion.IsPassThrough(stock.ImplementingType, stage))
                return null;
            witness = watchConsumer(witness, nameOfStage, stock.ImplementingType);
        }
        if (slot.Consumer is { } consumer)
        {
            if (consumer.Command.InvocationOperator != TokenKind.Unknown || consumer.Command.Redirections.Count != 0 ||
                CalculatedPipelineCompletion.HasExplicitInput(consumer.Command) ||
                consumer.Command.GetCommandName() is not { } consumerName ||
                findConsumer(consumerName, IsSourceCommand) is not CmdletInfo cmdlet ||
                !CalculatedPipelineCompletion.SupportsShapeConsumer(cmdlet.ImplementingType, consumer))
                return null;
            witness = watchConsumer(witness, consumerName, cmdlet.ImplementingType);
        }

        if (declaration.Shape is Shape.Record(var fields))
        {
            // Native rows remain first for a draft. Never ask native completion to load a workspace module.
            var rows = local ? readNative().Where(row => row.Kind is CompletionKind.Property or CompletionKind.Method &&
                row.ReplacementIndex == slot.Start && row.ReplacementLength == slot.Length).ToList() : [];
            var changed = false;
            foreach (var field in fields.Order(Names))
            {
                if (!field.StartsWith(slot.Prefix, StringComparison.OrdinalIgnoreCase) ||
                    slot.Consumer?.IsMember == false && WildcardPattern.ContainsWildcardCharacters(field)) continue;
                var insertion = !slot.Quoted && CalculatedPipelineCompletion.IsIdentifier(field) ? field :
                    $"'{CodeGeneration.EscapeSingleQuotedStringContent(field)}'";
                var index = rows.FindIndex(row => row.Kind == CompletionKind.Property && Names.Equals(row.ListItemText, field));
                if (index >= 0 && rows[index].CompletionText == insertion) continue;
                var candidate = new CompletionItem(insertion, field, $"Source record output: {declaration.Path}\n{field}",
                    slot.Start, slot.Length, CompletionKind.Property) { SourceDiskWitness = witness };
                // The SDK can return a matching property with an unescaped quote in its insertion.
                if (index >= 0) rows[index] = candidate;
                else rows.Add(candidate);
                changed = true;
            }
            return changed ? rows.ToArray() : null;
        }
        if (slot.Quoted) return null;

        // Ask the SDK only about a typed null and an exact member prefix. Neither
        // the source producer nor an argument completer on the consumer can run here.
        if (declaration.Shape is not Shape.Clr(var typeName)) return null;
        var probe = $"([{typeName}]$null).";
        var typedRows = complete(probe + slot.Prefix, probe.Length + slot.Prefix.Length);
        return typedRows.Where(row => row.ReplacementIndex == probe.Length && row.ReplacementLength == slot.Prefix.Length &&
                (row.Kind == CompletionKind.Property || slot.Consumer?.IsMember != false && row.Kind == CompletionKind.Method))
            .Select(row => row with
            {
                ReplacementIndex = slot.Start,
                ReplacementLength = slot.Length,
                ToolTip = $"Declared output: {declaration.Path}\n{row.ToolTip}",
                SourceDiskWitness = witness
            }).ToArray();

        bool IsSourceCommand(string candidate) => declaration.PossibleShadows.Contains(candidate[(candidate.LastIndexOf('\\') + 1)..]) ||
            script.Find(node => node is FunctionDefinitionAst function &&
                Names.Equals(CommandSignatureContext.UnqualifiedName(function), candidate[(candidate.LastIndexOf('\\') + 1)..]), true) is not null;
    }

    private static Declaration? ReadDraftDeclaration(ScriptBlockAst script, Slot slot, StringConstantExpressionAst name,
        Token[] tokens, ParseError[] errors, Func<string, VariablePath?, IDefinitionDiskWitness?> witnessBinding,
        bool allowDeclaredType, CancellationToken token)
    {
        if (name.Value != name.Extent.Text || !CommandSignatureContext.IsBareName(name.Value) ||
            script.UsingStatements.Count != 0 || slot.Producer.Parent is not PipelineAst pipeline ||
            EditorDraftScope.FindInvocationBody(script, slot.Producer, tokens, errors, allowNamedBlocks: false) is not { } body ||
            FindProducerStatement(pipeline, body.Block) is not { } use ||
            body.Block.Traps is { Count: > 0 } || body.Scope.Attributes.Count != 0 ||
            (body.Scope.ParamBlock?.Parameters ?? (body.Scope.Parent as FunctionDefinitionAst)?.Parameters)?.Any(
                parameter => parameter.DefaultValue is not null) == true)
            return null;

        // Only declarative setup in this scope can precede the selected call. Opaque
        // commands, control flow and function/alias-provider writes can rebind it.
        foreach (var statement in body.Block.Statements.TakeWhile(statement => !ReferenceEquals(statement, use)))
        {
            token.ThrowIfCancellationRequested();
            if (WorkspaceModuleExports.IsLiteralInitializer(statement) ||
                statement is FunctionDefinitionAst definition && CommandSignatureContext.IsDeclarationIn(body.Block, definition,
                    CommandSignatureContext.GetFunctionNameToken(definition, tokens), tokens, errors, use.Extent.StartOffset, allowFilter: true))
                continue;
            return null;
        }

        if (CommandSignatureContext.FindDraftFunction(script, slot.Producer, name.Value, tokens, errors) is not { } function ||
            ReadShape(function.Body, script, allowDeclaredType, token) is not { } shape ||
            witnessBinding(name.Value, slot.Receiver) is not { } witness)
            return null;
        return new(shape, $"{function.Name} in this draft", new HashSet<string>(Names), witness);
    }

    private static Slot? FindMember(ScriptBlockAst script, string text, int caret, bool inserted, Func<VariablePath, bool> hasLiveVariable)
    {
        var member = script.Find(node => node is MemberExpressionAst { Static: false, Member: StringConstantExpressionAst field } candidate &&
            candidate is not InvokeMemberExpressionAst && ReadWord(field, text, caret) is not null &&
            field.Extent.StartOffset == candidate.Expression.Extent.EndOffset + (candidate.NullConditional ? 2 : 1), true) as MemberExpressionAst;
        if (member?.Member is not StringConstantExpressionAst word || ReadWord(word, text, caret) is not { } span)
            return null;
        var length = inserted ? 0 : span.Length;
        var receiver = CalculatedPipelineCompletion.UnwrapResultIndex(member.Expression);
        var expression = receiver is VariableExpressionAst variable
            ? CalculatedPipelineCompletion.FindAssignedPipeline(member, variable, hasLiveVariable)
            : CalculatedPipelineCompletion.ResultPipeline(receiver);
        if (expression is not null && FromPipeline(expression, expression.PipelineElements.Count) is { } output)
            return new(output.Producer, span.Start, length, span.Prefix, null, output.Stages, span.Quoted,
                (receiver as VariableExpressionAst)?.VariablePath);
        return CalculatedPipelineCompletion.FindConsumer(word) is { IsMember: true } consumer
            ? FromConsumer(consumer, span.Start, length, span.Prefix, span.Quoted, hasLiveVariable) : null;
    }

    private static Slot? FindProperty(ScriptBlockAst script, string text, int caret, Func<VariablePath, bool> hasLiveVariable)
    {
        foreach (var word in script.FindAll(node => node is StringConstantExpressionAst ast &&
                     ast.Extent.StartOffset <= caret && ast.Extent.EndOffset >= caret, true).Cast<StringConstantExpressionAst>())
        {
            if (ReadWord(word, text, caret) is { } span &&
                CalculatedPipelineCompletion.FindShapeConsumer(word) is { IsMember: false } consumer &&
                FromConsumer(consumer, span.Start, span.Length, span.Prefix, span.Quoted, hasLiveVariable) is { } slot)
                return slot;
        }

        foreach (var command in script.FindAll(node => node is CommandAst ast &&
                     ast.Extent.StartOffset < caret && ast.Extent.EndOffset <= text.Length, true).Cast<CommandAst>())
        {
            if (command.CommandElements[^1] is CommandParameterAst { Argument: null } parameter && parameter.Extent.EndOffset < caret &&
                text.AsSpan(parameter.Extent.EndOffset, caret - parameter.Extent.EndOffset).IndexOfAnyExcept(' ', '\t') < 0 &&
                FromConsumer(new(command, parameter.ParameterName, IsMember: false), caret, 0, "", false, hasLiveVariable) is { } empty)
                return empty;
        }
        return null;
    }

    private static (int Start, int Length, string Prefix, bool Quoted)? ReadWord(StringConstantExpressionAst word, string text, int caret)
    {
        var start = word.Extent.StartOffset;
        var end = word.Extent.EndOffset;
        if (caret < start || caret > end) return null;
        if (word.StringConstantType == StringConstantType.BareWord && word.Value == word.Extent.Text &&
            CommandSignatureContext.IsBareName(word.Value))
            return (start, end - start, text[start..caret], false);
        if (word.StringConstantType == StringConstantType.SingleQuoted && start < caret && text[end - 1] == '\'')
            return (start, end - start, text[(start + 1)..Math.Min(caret, end - 1)].Replace("''", "'", StringComparison.Ordinal), true);
        return null;
    }

    private static Slot? FromConsumer(CalculatedPipelineCompletion.Consumer consumer, int start, int length, string prefix, bool quoted,
        Func<VariablePath, bool> hasLiveVariable)
    {
        if (consumer.Command.Parent is not PipelineAst { Background: false } pipeline) return null;
        var end = pipeline.PipelineElements.IndexOf(consumer.Command);
        if (end is < 1 or > 16) return null;
        if (FromPipeline(pipeline, end) is { } output)
            return new(output.Producer, start, length, prefix, consumer, output.Stages, quoted);
        if (pipeline.PipelineElements[0] is not CommandExpressionAst
                { Redirections.Count: 0, Expression: VariableExpressionAst receiver } ||
            CalculatedPipelineCompletion.FindAssignedPipeline(receiver, receiver, hasLiveVariable) is not { } assigned ||
            FromPipeline(assigned, assigned.PipelineElements.Count) is not { } upstream ||
            ReadStages(pipeline, end) is not { } downstream)
            return null;
        return new(upstream.Producer, start, length, prefix, consumer, [.. upstream.Stages, .. downstream], quoted, receiver.VariablePath);
    }

    private static (CommandAst Producer, CommandAst[] Stages)? FromPipeline(PipelineAst pipeline, int end) =>
        pipeline.PipelineElements[0] is CommandAst producer && ReadStages(pipeline, end) is { } stages ? (producer, stages) : null;

    private static CommandAst[]? ReadStages(PipelineAst pipeline, int end) =>
        !pipeline.Background && end is >= 1 and <= 16 && pipeline.PipelineElements.Skip(1).Take(end - 1).All(stage => stage is CommandAst)
            ? pipeline.PipelineElements.Skip(1).Take(end - 1).Cast<CommandAst>().ToArray() : null;

    internal static StatementAst? FindProducerStatement(PipelineAst pipeline, NamedBlockAst block)
    {
        if (ReferenceEquals(pipeline.Parent, block)) return pipeline;
        if (pipeline.PipelineElements[0] is not CommandAst) return null;
        if (pipeline.Parent is AssignmentStatementAst
            {
                Operator: TokenKind.Equals, Left: VariableExpressionAst { VariablePath.IsUnqualified: true }
            } assignment && ReferenceEquals(assignment.Right, pipeline) && ReferenceEquals(assignment.Parent, block))
            return assignment;
        if (pipeline.Parent is ParenExpressionAst or StatementBlockAst { Parent: ArrayExpressionAst })
        {
            var expression = pipeline.Parent is ParenExpressionAst paren ? (ExpressionAst)paren : (ArrayExpressionAst)pipeline.Parent.Parent!;
            var receiver = expression.Parent is IndexExpressionAst index ? index : expression;
            if (receiver.Parent is MemberExpressionAst { Static: false } member &&
                ReferenceEquals(CalculatedPipelineCompletion.UnwrapResultIndex(member.Expression), expression) &&
                DraftMethodReceiver.FindBody(member) is { } body && ReferenceEquals(body.Block, block))
                return block.Statements[body.Index];
        }
        return null;
    }

    private static string? GetDeclaredType(ScriptBlockAst body, ScriptBlockAst? typeScope)
    {
        var attributes = body.ParamBlock?.Attributes.Where(attribute => attribute.TypeName.FullName is var name &&
            (Names.Equals(name, "OutputType") || Names.Equals(name, "OutputTypeAttribute") ||
             Names.Equals(name, "System.Management.Automation.OutputTypeAttribute"))).Take(2).ToArray();
        if (attributes is not [{ NamedArguments.Count: 0, PositionalArguments: [TypeExpressionAst literal] } attribute] ||
            typeScope?.Find(node => node is TypeDefinitionAst declared && (Names.Equals(declared.Name, "OutputType") ||
                Names.Equals(declared.Name, "OutputTypeAttribute") || Names.Equals(declared.Name, literal.TypeName.FullName)), true) is not null ||
            attribute.TypeName.GetReflectionAttributeType() != typeof(OutputTypeAttribute) ||
            literal.TypeName is not TypeName || MethodSignatureContext.ResolveType(literal.TypeName) is not { FullName: { } name } type ||
            !MethodSignatureContext.SupportsDraftReceiver(type) || type.IsArray || !type.IsVisible ||
            !name.Split('.').All(part => CommandSignatureContext.IsBareName(part)))
            return null;
        return name;
    }

    internal static Shape? ReadShape(ScriptBlockAst body, ScriptBlockAst? typeScope, bool allowDeclaredType, CancellationToken token) =>
        SourceRecordOutput.Read(body, token) is { } fields ? new Shape.Record(fields) :
        allowDeclaredType && GetDeclaredType(body, typeScope) is { } name ? new Shape.Clr(name) : null;

    internal abstract record Shape
    {
        internal sealed record Clr(string TypeName) : Shape;
        internal sealed record Record(string[] Fields) : Shape;
    }
    internal sealed record Declaration(Shape Shape, string Path, IReadOnlySet<string> PossibleShadows,
        IDefinitionDiskWitness Witness);
    private sealed record Slot(CommandAst Producer, int Start, int Length, string Prefix, CalculatedPipelineCompletion.Consumer? Consumer,
        CommandAst[] Stages, bool Quoted, VariablePath? Receiver = null);
}
