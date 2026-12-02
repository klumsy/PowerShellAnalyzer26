using System.Management.Automation;
using System.Management.Automation.Language;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.PowerShell;

internal static class DraftObjectMemberCompletion
{
    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;
    private static readonly HashSet<string> Reserved = new(
        ["PSBase", "PSAdapted", "PSExtended", "PSObject", "PSTypeNames", "PSTypeName"], Names);

    internal static CompletionItem[] Append(string source, int caret, CompletionItem[] native,
        Func<VariablePath, bool> hasLiveVariable, CancellationToken token)
    {
        if (source.Length > 65_536 || caret < 2 || caret > source.Length ||
            native.Any(item => item.Kind is not (CompletionKind.Property or CompletionKind.Method)))
            return native;
        var beforeCaret = source.AsSpan(0, caret);
        if (!beforeCaret.Contains('.') || !beforeCaret.Contains("@{", StringComparison.Ordinal) ||
            !beforeCaret.Contains("pscustomobject", StringComparison.OrdinalIgnoreCase))
            return native;

        token.ThrowIfCancellationRequested();
        if (PowerShellScriptParseService.ParseGuardedEditorSource(source, out _, out var errors) is not { } script ||
            errors.Any(error => error.ErrorId != "MissingPropertyName" ||
                error.Extent.StartOffset != caret || error.Extent.EndOffset != caret) ||
            HasConflictingLiteralType(script))
            return native;

        var matches = script.FindAll(node => node is MemberExpressionAst member &&
            member is not InvokeMemberExpressionAst && !member.Static && ReadSlot(member) is not null, true).Take(2).ToArray();
        if (matches is not [MemberExpressionAst access] || ReadSlot(access) is not { } slot ||
            native.Any(item => item.ReplacementIndex != slot.Start || item.ReplacementLength != slot.Length) ||
            Resolve(access, access.Expression, hasLiveVariable, token) is not { } receiver ||
            ReadRecord(receiver) is not { } fields)
            return native;

        var existing = native.Select(item => item.ListItemText).ToHashSet(Names);
        var additional = fields.Keys.Where(name => name.StartsWith(slot.Prefix, StringComparison.OrdinalIgnoreCase))
            .Order(Names).Where(existing.Add)
            .Select(name => new CompletionItem(slot.Quoted || !IsBare(name)
                    ? $"'{CodeGeneration.EscapeSingleQuotedStringContent(name)}'" : name,
                name, $"Source record field\n{name}", slot.Start, slot.Length, CompletionKind.Property))
            .ToArray();
        return additional.Length == 0 ? native : [.. native, .. additional];

        (int Start, int Length, string Prefix, bool Quoted)? ReadSlot(MemberExpressionAst member)
        {
            var start = member.Expression.Extent.EndOffset + (member.NullConditional ? 2 : 1);
            var end = member.Extent.EndOffset;
            if (start > caret || caret > end || source[start - 1] != '.' ||
                member.NullConditional && source[start - 2] != '?')
                return null;
            if (member.Member is ErrorExpressionAst && start == caret && end == caret && errors.Length == 1)
                return (start, 0, "", false);
            if (member.Member is not StringConstantExpressionAst name ||
                name.Extent.StartOffset != start || name.Extent.EndOffset != end)
                return null;
            if (name.StringConstantType == StringConstantType.BareWord && IsBare(name.Value) &&
                source.AsSpan(start, end - start).SequenceEqual(name.Value))
                return (start, end - start, source[start..caret], false);
            if (name.StringConstantType == StringConstantType.SingleQuoted && source[start] == '\'' &&
                source[end - 1] == '\'' && start < caret && caret < end)
                return (start, end - start, source[(start + 1)..caret].Replace("''", "'", StringComparison.Ordinal), true);
            return null;
        }
    }

    internal static CompletionItem[]? CompleteIndex(string source, int caret, Func<VariablePath, bool> hasLiveVariable,
        CancellationToken token)
    {
        if (source.Length > 65_536 || caret < 2 || caret > source.Length)
            return null;
        var prefix = source.AsSpan(0, caret);
        if (!prefix.Contains("@{", StringComparison.Ordinal) ||
            prefix[^1] != '[' && !prefix.Contains("['", StringComparison.Ordinal) && !prefix.Contains("[\"", StringComparison.Ordinal) ||
            PowerShellScriptParseService.ParseGuardedEditorSource(source, out _, out var errors) is not { } script ||
            errors.Any(error => error.ErrorId != "MissingArrayIndexExpression" ||
                error.Extent.StartOffset != caret || error.Extent.EndOffset != caret) ||
            HasConflictingLiteralType(script))
            return null;

        var matches = script.FindAll(node => node is IndexExpressionAst index && ReadSlot(index) is not null, true).Take(2).ToArray();
        if (matches is not [IndexExpressionAst access] || ReadSlot(access) is not { } slot ||
            Resolve(access, access.Target, hasLiveVariable, token) is not { } receiver ||
            ReadDictionary(receiver) is not { } keys)
            return null;

        return keys.Keys.Where(key => key.StartsWith(slot.Prefix, StringComparison.OrdinalIgnoreCase))
            .Order(Names).Select(key => new CompletionItem(IndexKeyCompletion.QuoteKey(key), key,
                $"Source dictionary key\n{key}", slot.Start, slot.Length, CompletionKind.Property)).ToArray();

        (int Start, int Length, string Prefix)? ReadSlot(IndexExpressionAst index)
        {
            if (!IndexKeyCompletion.TryGetBracket(source, index, out var bracket)) return null;
            var start = bracket + 1;
            if (caret == start && IndexKeyCompletion.IsEmptyIndex(source, index, bracket) && errors.Length == 1)
                return (start, 0, "");
            if (errors.Length != 0 || index.Index is not StringConstantExpressionAst literal ||
                literal.Extent.StartOffset != start || caret <= start || caret >= literal.Extent.EndOffset)
                return null;
            var prefix = source.AsSpan(start + 1, caret - start - 1);
            var end = literal.Extent.EndOffset;
            if (literal.StringConstantType == StringConstantType.SingleQuoted && source[start] == '\'' && source[end - 1] == '\'')
            {
                var decoded = prefix.ToString().Replace("''", "'", StringComparison.Ordinal);
                return literal.Value.StartsWith(decoded, StringComparison.Ordinal) ? (start, end - start, decoded) : null;
            }
            if (literal.StringConstantType == StringConstantType.DoubleQuoted && source[start] == '"' && source[end - 1] == '"' &&
                prefix.IndexOfAny('`', '"', '$') < 0 && literal.Value.AsSpan().StartsWith(prefix, StringComparison.Ordinal))
                return (start, end - start, prefix.ToString());
            return null;
        }
    }

    private static ExpressionAst? Resolve(ExpressionAst access, ExpressionAst receiver,
        Func<VariablePath, bool> hasLiveVariable, CancellationToken token)
    {
        return Visit(receiver, bindVariable: true, depth: 0);

        ExpressionAst? Visit(ExpressionAst expression, bool bindVariable, int depth)
        {
            token.ThrowIfCancellationRequested();
            if (depth == 12) return null;
            return expression switch
            {
                ParenExpressionAst { Pipeline: PipelineAst { PipelineElements: [CommandExpressionAst { Redirections.Count: 0 } inner] } } =>
                    Visit(inner.Expression, bindVariable, depth + 1),
                VariableExpressionAst { Splatted: false } variable when bindVariable =>
                    FindInitializer(access, variable, hasLiveVariable) is { } initializer
                        ? Visit(initializer, bindVariable: false, depth + 1) : null,
                MemberExpressionAst { Static: false, Member: StringConstantExpressionAst property } member
                    when member is not InvokeMemberExpressionAst =>
                    Visit(member.Expression, bindVariable, depth + 1) is { } parent &&
                    (ReadRecord(parent) ?? (Reserved.Contains(property.Value) ? null : ReadDictionary(parent)))
                        ?.GetValueOrDefault(property.Value) is { } value
                        ? Visit(value, bindVariable: false, depth + 1) : null,
                IndexExpressionAst { Index: StringConstantExpressionAst key } indexed =>
                    Visit(indexed.Target, bindVariable, depth + 1) is { } mapping &&
                    ReadDictionary(mapping)?.GetValueOrDefault(key.Value) is { } value
                        ? Visit(value, bindVariable: false, depth + 1) : null,
                IndexExpressionAst { Index: ConstantExpressionAst { Value: int index } } indexed when index >= 0 =>
                    Visit(indexed.Target, bindVariable, depth + 1) is { } collection &&
                    ReadLiteralItem(collection, index) is { } value
                        ? Visit(value, bindVariable: false, depth + 1) : null,
                _ => expression
            };
        }
    }

    private static bool HasConflictingLiteralType(ScriptBlockAst script) =>
        script.Find(node => node is TypeDefinitionAst type &&
            (Names.Equals(type.Name, "pscustomobject") || Names.Equals(type.Name, "ordered")), true) is not null;

    private static ExpressionAst? FindInitializer(ExpressionAst access, VariableExpressionAst receiver,
        Func<VariablePath, bool> hasLiveVariable)
    {
        if (LocalName(receiver) is not { } name || hasLiveVariable(receiver.VariablePath) ||
            DraftMethodReceiver.FindBody(access) is not { } body)
            return null;

        // An earlier type constraint can persist across subsequent untyped writes.
        var parameters = body.Scope.ParamBlock?.Parameters ?? body.Function?.Parameters;
        if (parameters?.Any(parameter => Names.Equals(LocalName(parameter.Name), name)) == true ||
            body.Scope.Find(node => node is ConvertExpressionAst { Child: VariableExpressionAst variable, Parent: AssignmentStatementAst assignment } cast &&
                ReferenceEquals(assignment.Left, cast) && Names.Equals(LocalName(variable), name), searchNestedScriptBlocks: false) is not null)
            return null;

        for (var i = body.Index - 1; i >= 0 && body.Index - i <= 16; i--)
        {
            switch (body.Block.Statements[i])
            {
                case AssignmentStatementAst { Operator: TokenKind.Equals, Left: VariableExpressionAst target,
                    Right: CommandExpressionAst { Redirections.Count: 0 } value } when LocalName(target) is { } targetName:
                    if (Names.Equals(targetName, name)) return value.Expression;
                    if (value.Expression is ConstantExpressionAst) continue;
                    return null;
                case FunctionDefinitionAst { IsWorkflow: false }:
                    continue;
                default:
                    // A command, member write, control flow or callback can mutate or replace the record.
                    return null;
            }
        }
        return null;
    }

    private static string? LocalName(VariableExpressionAst variable) => variable.VariablePath is { } path
        ? path.IsUnqualified ? path.UserPath : path.IsLocal ? path.UserPath[(path.UserPath.IndexOf(':') + 1)..] : null : null;

    private static Dictionary<string, ExpressionAst?>? ReadRecord(ExpressionAst expression)
    {
        if (expression is not ConvertExpressionAst record || !Names.Equals(record.Type.TypeName.FullName, "pscustomobject"))
            return null;
        return ReadDictionary(record.Child, recordFields: true);
    }

    private static Dictionary<string, ExpressionAst?>? ReadDictionary(ExpressionAst expression, bool recordFields = false)
    {
        if (expression is ConvertExpressionAst ordered && Names.Equals(ordered.Type.TypeName.FullName, "ordered"))
            expression = ordered.Child;
        if (expression is not HashtableAst table || table.KeyValuePairs.Count > 128)
            return null;
        var fields = new Dictionary<string, ExpressionAst?>(Names);
        foreach (var (key, value) in table.KeyValuePairs)
        {
            if (key is not StringConstantExpressionAst literal || string.IsNullOrWhiteSpace(literal.Value) ||
                literal.Value.Length > 256 || literal.Value.Any(char.IsControl) || recordFields && Reserved.Contains(literal.Value) ||
                !fields.TryAdd(literal.Value,
                    value is PipelineAst { PipelineElements: [CommandExpressionAst { Redirections.Count: 0 } field] }
                        ? field.Expression : null))
                return null;
        }
        return fields;
    }

    private static ExpressionAst? ReadLiteralItem(ExpressionAst expression, int index)
    {
        IReadOnlyList<ExpressionAst?>? values = expression switch
        {
            ArrayLiteralAst list => list.Elements,
            ArrayExpressionAst { SubExpression: { Traps: null or { Count: 0 },
                Statements: [PipelineAst { PipelineElements: [CommandExpressionAst { Redirections.Count: 0,
                    Expression: ArrayLiteralAst list }] }] } } => list.Elements,
            ArrayExpressionAst array when array.SubExpression is { Traps: null or { Count: 0 }, Statements.Count: <= 64 } =>
                array.SubExpression.Statements.Select(statement =>
                    statement is PipelineAst { PipelineElements: [CommandExpressionAst { Redirections.Count: 0 } item] }
                        ? item.Expression : null).ToArray(),
            _ => null
        };
        return values is { Count: <= 64 } && index < values.Count &&
            values.All(item => item is ConstantExpressionAst ||
                item is not null && (ReadRecord(item) is not null || ReadDictionary(item) is not null)) ? values[index] : null;
    }

    private static bool IsBare(string name) => name.Length != 0 &&
        (char.IsLetter(name[0]) || name[0] == '_') && name.All(ch => char.IsLetterOrDigit(ch) || ch == '_');
}
