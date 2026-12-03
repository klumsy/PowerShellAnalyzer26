using System.Management.Automation;
using System.Management.Automation.Language;
using Microsoft.PowerShell.Commands;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.PowerShell;

internal static class DeclaredOutputTypeCompletion
{
    private const string EmptyMember = "PsaDeclaredOutputMember";
    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;

    internal static CompletionItem[]? TryComplete(string source, int caret, WorkspaceCompletionRequest? request,
        Func<WorkspaceCompletionRequest, VariablePath?, Declaration?> resolve, Func<VariablePath, bool> hasLiveVariable,
        Func<string, VariablePath?, IDefinitionDiskWitness?> witnessDraftBinding,
        Func<CompletionItem[]> readNative,
        Func<string, Func<string, bool>, CommandInfo?> findConsumer, Func<string, int, CompletionItem[]> complete,
        Func<IDefinitionDiskWitness, string, Type, IDefinitionDiskWitness> watchConsumer,
        CancellationToken token)
    {
        var original = request?.Caller.Text ?? source;
        var mightBeLocal = original.Contains("OutputType", StringComparison.OrdinalIgnoreCase);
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
            (FindMember(script, text, caret, inserted, hasLiveVariable) ?? FindProperty(script, text, caret)) is not { } slot ||
            slot.Producer is not { InvocationOperator: TokenKind.Unknown or TokenKind.Ampersand, Redirections.Count: 0,
                CommandElements: [var name, ..] } ||
            name.Extent.EndOffset > slot.Start || EditorDraftScope.HasUncertainParameters(slot.Producer))
            return null;

        var declaration = mightBeLocal && preamble is null
            && slot.Producer.InvocationOperator == TokenKind.Unknown && name is StringConstantExpressionAst { StringConstantType: StringConstantType.BareWord } bare
            ? ReadDraftDeclaration(script, slot, bare, tokens, errors, witnessDraftBinding, token) : null;
        // Existing SDK inference (and custom completion) wins for same-buffer declarations.
        if (declaration is not null && readNative().Length > 0) return null;
        if (declaration is null && mightBeExternal && request is not null)
            declaration = resolve(request with { Caller = request.Caller with { Text = original }, CaretOffset = name.Extent.StartOffset }, slot.Receiver);
        if (declaration is null) return null;
        var witness = declaration.Witness;
        if (slot.Consumer is { } consumer)
        {
            if (consumer.Command.InvocationOperator != TokenKind.Unknown || consumer.Command.Redirections.Count != 0 ||
                consumer.Command.GetCommandName() is not { } consumerName ||
                findConsumer(consumerName, IsSourceCommand) is not CmdletInfo cmdlet ||
                !SupportsPropertyBinding(cmdlet.ImplementingType, consumer))
                return null;
            witness = watchConsumer(witness, consumerName, cmdlet.ImplementingType);
        }

        // Ask the SDK only about a typed null and an exact member prefix. Neither
        // the source producer nor an argument completer on the consumer can run here.
        var probe = $"([{declaration.TypeName}]$null).";
        var rows = complete(probe + slot.Prefix, probe.Length + slot.Prefix.Length);
        return rows.Where(row => row.ReplacementIndex == probe.Length && row.ReplacementLength == slot.Prefix.Length &&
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
        CancellationToken token)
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
            GetDeclaredType(function.Body, script) is not { } type || witnessBinding(name.Value, slot.Receiver) is not { } witness)
            return null;
        return new(type, $"{function.Name} in this draft", new HashSet<string>(Names), witness);
    }

    private static Slot? FindMember(ScriptBlockAst script, string text, int caret, bool inserted, Func<VariablePath, bool> hasLiveVariable)
    {
        var member = script.Find(node => node is MemberExpressionAst { Static: false, Member: StringConstantExpressionAst field } candidate &&
            candidate is not InvokeMemberExpressionAst && ReadWord(field, text, caret) is not null &&
            field.Extent.StartOffset == candidate.Expression.Extent.EndOffset + (candidate.NullConditional ? 2 : 1), true) as MemberExpressionAst;
        if (member?.Member is not StringConstantExpressionAst word || ReadWord(word, text, caret) is not { } span)
            return null;
        VariablePath? receiverPath = null;
        var pipeline = member.Expression switch
        {
            ParenExpressionAst { Pipeline: PipelineAst { PipelineElements: [CommandAst] } direct } => direct,
            VariableExpressionAst { VariablePath.IsUnqualified: true } receiver
                when DraftMethodReceiver.FindBody(member) is { Index: > 0 } body && !hasLiveVariable(receiver.VariablePath) &&
                body.Block.Statements[body.Index - 1] is AssignmentStatementAst
                {
                    Operator: TokenKind.Equals, Left: VariableExpressionAst { VariablePath.IsUnqualified: true } target,
                    Right: PipelineAst { PipelineElements: [CommandAst] } assigned
                } && Names.Equals(receiver.VariablePath.UserPath, target.VariablePath.UserPath) => assigned,
            _ => null
        };
        if (pipeline is not null && member.Expression is VariableExpressionAst variable) receiverPath = variable.VariablePath;
        var length = inserted ? 0 : span.Length;
        if (pipeline?.PipelineElements[0] is CommandAst producer)
            return new(producer, span.Start, length, span.Prefix, null, receiverPath);
        return CalculatedPipelineCompletion.FindConsumer(word) is { IsMember: true } consumer && LeadingProducer(consumer.Command) is { } leading
            ? new(leading, span.Start, length, span.Prefix, consumer) : null;
    }

    private static Slot? FindProperty(ScriptBlockAst script, string text, int caret)
    {
        foreach (var command in script.FindAll(node => node is CommandAst ast &&
                     ast.Extent.StartOffset < caret && ast.Extent.EndOffset <= text.Length, true).Cast<CommandAst>())
        {
            if (LeadingProducer(command) is not { } producer ||
                command.CommandElements is not [_, CommandParameterAst parameter, ..])
                continue;
            var consumer = new CalculatedPipelineCompletion.Consumer(command, parameter.ParameterName, IsMember: false);
            if (command.CommandElements.Count == 2 && parameter.Argument is null && parameter.Extent.EndOffset < caret &&
                text.AsSpan(parameter.Extent.EndOffset, caret - parameter.Extent.EndOffset).IndexOfAnyExcept(' ', '\t') < 0)
                return new(producer, caret, 0, "", consumer);
            var value = command.CommandElements switch
            {
                [_, CommandParameterAst { Argument: { } inline }] => inline,
                [_, CommandParameterAst { Argument: null }, ExpressionAst separate] => separate,
                _ => null
            };
            var words = value is ArrayLiteralAst list ? list.Elements.OfType<StringConstantExpressionAst>() :
                value is StringConstantExpressionAst word ? [word] : [];
            foreach (var option in words)
                if (ReadWord(option, text, caret) is { } span)
                    return new(producer, span.Start, span.Length, span.Prefix, consumer);
        }
        return null;
    }

    private static (int Start, int Length, string Prefix)? ReadWord(StringConstantExpressionAst word, string text, int caret)
    {
        var start = word.Extent.StartOffset;
        var end = word.Extent.EndOffset;
        return start <= caret && caret <= end && word.StringConstantType == StringConstantType.BareWord &&
            word.Value == word.Extent.Text && CommandSignatureContext.IsBareName(word.Value)
            ? (start, end - start, text[start..caret]) : null;
    }

    private static CommandAst? LeadingProducer(CommandAst consumer) => consumer.Parent is
        PipelineAst { PipelineElements: [CommandAst producer, var second, ..] } && ReferenceEquals(second, consumer) ? producer : null;

    private static bool SupportsPropertyBinding(Type type, CalculatedPipelineCompletion.Consumer consumer) =>
        CalculatedPipelineCompletion.SupportsConsumer(type, consumer) ||
        !consumer.IsMember && type == typeof(SelectObjectCommand) && Names.Equals(consumer.Parameter, "Property");

    internal static StatementAst? FindProducerStatement(PipelineAst pipeline, NamedBlockAst block)
    {
        if (ReferenceEquals(pipeline.Parent, block)) return pipeline;
        if (pipeline.PipelineElements is not [CommandAst]) return null;
        if (pipeline.Parent is AssignmentStatementAst
            {
                Operator: TokenKind.Equals, Left: VariableExpressionAst { VariablePath.IsUnqualified: true }
            } assignment && ReferenceEquals(assignment.Right, pipeline) && ReferenceEquals(assignment.Parent, block))
            return assignment;
        if (pipeline.Parent is ParenExpressionAst { Parent: MemberExpressionAst { Static: false } member } paren &&
            ReferenceEquals(member.Expression, paren) && DraftMethodReceiver.FindBody(member) is { } body &&
            ReferenceEquals(body.Block, block))
            return block.Statements[body.Index];
        return null;
    }

    internal static string? GetDeclaredType(ScriptBlockAst body, ScriptBlockAst? typeScope = null)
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

    internal sealed record Declaration(string TypeName, string Path, IReadOnlySet<string> PossibleShadows,
        IDefinitionDiskWitness Witness);
    private sealed record Slot(CommandAst Producer, int Start, int Length, string Prefix, CalculatedPipelineCompletion.Consumer? Consumer,
        VariablePath? Receiver = null);
}
