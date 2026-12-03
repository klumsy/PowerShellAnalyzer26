using System.Management.Automation;
using System.Management.Automation.Language;
using System.Management.Automation.Runspaces;
using System.Reflection;
using Microsoft.PowerShell.Commands;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.PowerShell;

internal static class ObjectEventNameCompletion
{
    private const string Command = "Register-ObjectEvent";
    private const string EmptySlot = "PsaEventNameSlot";
    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;
    private static readonly string[] Positional = ["InputObject", "EventName", "SourceIdentifier", "Action"];

    internal static CompletionItem[]? TryComplete(string source, int caret, Runspace runspace,
        MethodSignatureContext.ReadVariable read, Func<VariablePath, bool> hasVariable,
        Func<string, Func<string, bool>, CommandInfo?> findCommand,
        Func<string, Func<string, bool>, Func<bool>, IDefinitionDiskWitness> watchBinding, Func<bool> hasNoDefaults,
        CancellationToken token)
    {
        if (source.Length > 65_536 || caret <= 0 || caret > source.Length ||
            !source.Contains(Command, StringComparison.OrdinalIgnoreCase) &&
            !source.Contains("-EventName", StringComparison.OrdinalIgnoreCase) ||
            !hasNoDefaults() ||
            source.Contains("#requires", StringComparison.OrdinalIgnoreCase) ||
            CommandSignatureContext.MayDiscoverFromKeyword(source) ||
            CommandSignatureContext.MayProbeAssembly(source, allowUnqualifiedTypeLists: true))
            return null;

        // Parse a complete, temporary argument at an empty slot. Only its original zero-width span is authored.
        var empty = source[caret - 1] is ' ' or '\t' or ':' &&
            (caret == source.Length || source[caret] is ' ' or '\t' or '\r' or '\n' or ';' or '|');
        var probe = empty ? source.Insert(caret, EmptySlot) : source;
        if (CommandSignatureContext.ParseWithIsolatedDynamicKeywords(probe, out var tokens, out var errors) is not { } script ||
            errors.Length != 0 || SignatureTokenStream.IsInComment(tokens, caret) ||
            script.Find(node => node is TypeDefinitionAst, true) is not null ||
            CommandSignatureContext.FindCommand(probe, empty ? caret + EmptySlot.Length : caret, includeDraft: false,
                script, tokens, errors) is not { Command: var invocation, InvocationName: var name } ||
            invocation is not { InvocationOperator: TokenKind.Unknown, Redirections.Count: 0,
                CommandElements: [StringConstantExpressionAst { StringConstantType: StringConstantType.BareWord } commandWord, ..] } ||
            commandWord.Value != commandWord.Extent.Text || EditorDraftScope.HasUncertainParameters(invocation) ||
            invocation.Parent is not PipelineAst { Background: false, PipelineElements: [var first, ..] } ||
            !ReferenceEquals(first, invocation) || DraftMethodReceiver.FindBody(invocation) is not { } body ||
            body.Scope.UsingStatements.Count != 0 || body.Scope.Attributes.Count != 0 ||
            (body.Scope.ParamBlock?.Parameters ?? body.Function?.Parameters)?.Any(parameter => parameter.DefaultValue is not null) == true ||
            findCommand(name, IsSourceFunction) is not CmdletInfo { ImplementingType: var actual } cmdlet ||
            actual != typeof(RegisterObjectEventCommand) || !BindArguments(invocation, cmdlet, out var input, out var value) ||
            ReadValueSlot(value, source, caret, empty) is not { } span)
            return null;

        var draft = DraftMethodReceiver.FindAt(invocation, input, errors);
        var previous = body.Index == 0 ? null : body.Block.Statements[body.Index - 1];
        var variable = DraftMethodReceiver.FindVariableReceiver(input);
        // In a draft, prior commands or control flow could change the command binding or receiver.
        // A literal setup and the adjacent typed binding/constructor do not require executing source.
        if (!body.Block.Statements.Take(body.Index).All(statement =>
                WorkspaceModuleExports.IsLiteralInitializer(statement) ||
                ReferenceEquals(statement, previous) && draft is not null && IsPassiveReceiverAssignment(statement)) ||
            variable is not null && draft is null && body.Block.Statements.Take(body.Index).Any(statement =>
                statement is AssignmentStatementAst { Left: VariableExpressionAst assigned } &&
                Names.Equals(assigned.VariablePath.UserPath, variable.VariablePath.UserPath)))
            return null;

        if (ResolveSource() is not { } receiver) return null;
        var witness = watchBinding(name, IsSourceFunction, () => ResolveSource() == receiver);
        var flags = BindingFlags.Public | BindingFlags.Static | (receiver.TypeLiteral ? 0 : BindingFlags.Instance);
        return receiver.Type.GetEvents(flags)
            .Where(item => item.Name.StartsWith(span.Prefix, StringComparison.OrdinalIgnoreCase) && CommandSignatureContext.IsBareName(item.Name))
            .GroupBy(item => item.Name, Names)
            .Where(group => group.Count() == 1)
            .Select(group => group.Single())
            .Where(item => item.EventHandlerType?.GetMethod("Invoke")?.ReturnType == typeof(void))
            .OrderBy(item => item.Name, Names)
            .Select(item =>
            {
                token.ThrowIfCancellationRequested();
                var insertion = span.Quote == '\0' ? item.Name : $"{span.Quote}{item.Name}{span.Quote}";
                return new CompletionItem(insertion, item.Name,
                    $".NET event on {MethodSignatureContext.FormatType(receiver.Type, qualified: false)}\n{item.Name}",
                    span.Start, span.Length, CompletionKind.ParameterValue) { SourceDiskWitness = witness };
            }).ToArray();

        bool IsSourceFunction(string candidate) => script.Find(node => node is FunctionDefinitionAst function &&
            Names.Equals(CommandSignatureContext.UnqualifiedName(function), candidate[(candidate.LastIndexOf('\\') + 1)..]), true) is not null;

        EventSource? ResolveSource()
        {
            var saved = Runspace.DefaultRunspace;
            try
            {
                Runspace.DefaultRunspace = runspace;
                if (Unwrap(input) is TypeExpressionAst literal)
                    return MethodSignatureContext.ResolveType(literal.TypeName) is { } type && IsSupported(type)
                        ? new(type, TypeLiteral: true) : null;
                if (draft?.DeclaredType is { } declared)
                    return MethodSignatureContext.ResolveType(declared) is { } type && IsSupported(type) && type != typeof(Type) && type != typeof(object)
                        ? new(type, TypeLiteral: false) : null;
                if (draft?.Initializer is { } initializer && variable is not null && !hasVariable(variable.VariablePath))
                {
                    if (Unwrap(initializer) is TypeExpressionAst assignedType)
                        return MethodSignatureContext.ResolveType(assignedType.TypeName) is { } type && IsSupported(type)
                            ? new(type, TypeLiteral: true) : null;
                    return MethodSignatureContext.ResolveInertReceiver(initializer, probe) is { } inferred && IsSupported(inferred)
                        ? new(inferred, TypeLiteral: false) : null;
                }

                if (draft is null && body.Function is null && body.Scope.ParamBlock is null)
                {
                    if (variable is not null && read(variable.VariablePath, out var stored) &&
                        (stored is PSObject wrapper ? wrapper.BaseObject : stored) is Type type)
                        return IsSupported(type) ? new(type, TypeLiteral: true) : null;
                    if ((body.Index == 0 || variable is not null) &&
                        MethodSignatureContext.ResolveCompletionReceiver(input, read, isStatic: false, probe) is { } live &&
                        IsSupported(live) && !typeof(Type).IsAssignableFrom(live))
                        return new(live, TypeLiteral: false);
                }
                return MethodSignatureContext.ResolveInertReceiver(input, probe) is { } direct && IsSupported(direct)
                    ? new(direct, TypeLiteral: false) : null;
            }
            catch (Exception ex) when (ex is RuntimeException or TypeLoadException or ReflectionTypeLoadException or
                FileLoadException or FileNotFoundException or NotSupportedException)
            {
                return null;
            }
            finally
            {
                Runspace.DefaultRunspace = saved;
            }
        }
    }

    private static bool BindArguments(CommandAst invocation, CmdletInfo cmdlet, out ExpressionAst input, out ExpressionAst value)
    {
        input = value = null!;
        var named = new Dictionary<string, ExpressionAst?>(Names);
        var arguments = new List<ExpressionAst>();
        for (var index = 1; index < invocation.CommandElements.Count; index++)
        {
            if (invocation.CommandElements[index] is CommandParameterAst parameter)
            {
                if (!cmdlet.Parameters.TryGetValue(parameter.ParameterName, out var metadata))
                {
                    // Exact aliases and unique abbreviations follow the built-in cmdlet's metadata.
                    var matching = cmdlet.Parameters.Values.Where(candidate => candidate.Aliases.Contains(parameter.ParameterName, Names))
                        .Take(2).ToArray();
                    if (matching.Length == 0)
                        matching = cmdlet.Parameters.Values.Where(candidate =>
                            candidate.Name.StartsWith(parameter.ParameterName, StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
                    if (matching is not [var match]) return false;
                    metadata = match;
                }

                var argument = parameter.Argument;
                if (argument is null && metadata.ParameterType != typeof(SwitchParameter) &&
                    (++index >= invocation.CommandElements.Count || (argument = invocation.CommandElements[index] as ExpressionAst) is null))
                    return false;
                if (!named.TryAdd(metadata.Name, argument)) return false;
            }
            else if (invocation.CommandElements[index] is ExpressionAst argument) arguments.Add(argument);
            else return false;
        }

        var available = Positional.Where(parameter => !named.ContainsKey(parameter)).ToArray();
        if (arguments.Count > available.Length) return false;
        for (var index = 0; index < arguments.Count; index++) named.Add(available[index], arguments[index]);
        input = named.GetValueOrDefault("InputObject")!;
        value = named.GetValueOrDefault("EventName")!;
        return input is not null && value is not null;
    }

    private static (int Start, int Length, string Prefix, char Quote)? ReadValueSlot(ExpressionAst expression, string source,
        int caret, bool empty)
    {
        if (expression is not StringConstantExpressionAst word) return null;
        var start = word.Extent.StartOffset;
        var end = word.Extent.EndOffset;
        if (empty)
            return start == caret && word.Value == EmptySlot && word.StringConstantType == StringConstantType.BareWord
                ? (caret, 0, "", '\0') : null;
        if (caret < start || caret > end || start >= end || end > source.Length) return null;
        if (word.StringConstantType == StringConstantType.BareWord && word.Extent.Text == word.Value &&
            CommandSignatureContext.IsBareName(word.Value))
            return (start, end - start, source[start..caret], '\0');
        if (word.StringConstantType is StringConstantType.SingleQuoted or StringConstantType.DoubleQuoted &&
            source[start] is '\'' or '"' && source[end - 1] == source[start] && start < caret)
        {
            var prefix = source[(start + 1)..Math.Min(caret, end - 1)];
            if (word.Value.StartsWith(prefix, StringComparison.Ordinal)) return (start, end - start, prefix, source[start]);
        }
        return null;
    }

    private static bool IsPassiveReceiverAssignment(StatementAst statement) => statement is AssignmentStatementAst
        { Right: CommandExpressionAst { Redirections.Count: 0, Expression: { } expression } } &&
        Unwrap(expression) is var value && (SourceRecordOutput.IsInertLiteral(value) || value is TypeExpressionAst ||
            value is InvokeMemberExpressionAst
                { Static: true, Expression: TypeExpressionAst, Member: StringConstantExpressionAst member } constructor &&
            Names.Equals(member.Value, "new") && (constructor.Arguments?.All(SourceRecordOutput.IsInertLiteral) ?? true));

    private static ExpressionAst Unwrap(ExpressionAst input)
    {
        while (input is ParenExpressionAst
               { Pipeline: PipelineAst { PipelineElements: [CommandExpressionAst { Redirections.Count: 0 } command] } })
            input = command.Expression;
        return input;
    }

    private static bool IsSupported(Type type) =>
        MethodSignatureContext.SupportsDraftReceiver(type) && !type.IsImport && !type.IsInterface;

    private sealed record EventSource(Type Type, bool TypeLiteral);
}
