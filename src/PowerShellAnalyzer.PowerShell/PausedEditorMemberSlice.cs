using System.Management.Automation.Language;

namespace PowerShellAnalyzer.PowerShell;

internal sealed class PausedEditorMemberSlice
{
    private PausedEditorMemberSlice(MemberSlot slot, int memberEnd)
    {
        ReceiverName = slot.Local?.Name;
        ReceiverAccesses = slot.Local?.Accesses ?? [];
        ReceiverStart = slot.ReceiverStart;
        ReceiverEnd = slot.ReceiverEnd;
        MemberStart = slot.Start;
        MemberEnd = memberEnd;
    }

    internal string? ReceiverName { get; }
    internal IReadOnlyList<StoredDebuggerAccess> ReceiverAccesses { get; }
    internal int ReceiverStart { get; }
    internal int ReceiverEnd { get; }
    internal int MemberStart { get; }
    internal int MemberEnd { get; }

    internal static PausedEditorMemberSlice? TryCreate(string source, int caret, int line, int column)
    {
        if ((uint)caret > (uint)source.Length || line < 1 || column < 1)
        {
            return null;
        }

        foreach (var slot in FindSlots(source, line, column))
        {
            if (slot.Start <= caret && caret <= slot.End)
            {
                return new PausedEditorMemberSlice(slot, slot.End);
            }
        }

        return null;
    }

    internal static PausedEditorMemberSlice? TryCreateDraftSlot(string source, int caret, ScriptBlockAst script)
    {
        var slots = FindSlots(source, 0, 0, script).Where(slot => slot.Start <= caret && caret <= slot.End)
            .Take(2).ToArray();
        if (slots is [var slot])
        {
            return new PausedEditorMemberSlice(slot, slot.End);
        }

        const string placeholder = "PsaImmediateMember";
        if (slots.Length != 0 || caret <= 0 || caret > source.Length || source[caret - 1] != '.')
        {
            return null;
        }
        var probe = source.Insert(caret, placeholder);
        return CommandSignatureContext.ParseWithoutDiscovery(probe) is { } parsed &&
            FindSlots(probe, 0, 0, parsed).FirstOrDefault(item => item.Start == caret && item.End == caret + placeholder.Length) is { } emptySlot
                ? new PausedEditorMemberSlice(emptySlot, caret) : null;
    }

    internal static PausedEditorMemberSlice? TryCreateOverlay(string frozenSource, string editorText, int caret, int line, int column,
        ScriptBlockAst? parsedSource = null)
    {
        if ((uint)caret > (uint)editorText.Length || line < 1 || column < 1)
        {
            return null;
        }

        PausedEditorMemberSlice? match = null;
        var lengthDelta = editorText.Length - frozenSource.Length;
        foreach (var slot in FindSlots(frozenSource, line, column, parsedSource))
        {
            // The entire length change must fit in this slot, leaving the operator and all other text intact.
            var start = slot.Start;
            var draftEnd = slot.End + lengthDelta;
            if (caret < start || caret > draftEnd ||
                !editorText.AsSpan(0, start).SequenceEqual(frozenSource.AsSpan(0, start)) ||
                !editorText.AsSpan(draftEnd).SequenceEqual(frozenSource.AsSpan(slot.End)))
            {
                continue;
            }

            var draft = editorText.AsSpan(start, draftEnd - start);
            if (!draft.IsEmpty && !CommandSignatureContext.IsBareName(draft))
            {
                continue;
            }

            if (match is not null)
            {
                return null;
            }

            match = new PausedEditorMemberSlice(slot, draftEnd);
        }

        return match;
    }

    private static IEnumerable<MemberSlot> FindSlots(string source, int line, int column, ScriptBlockAst? parsedSource = null)
    {
        if ((parsedSource ?? ParseFrozenSource(source)) is not { } script)
        {
            yield break;
        }

        foreach (var node in script.FindAll(ast => ast is MemberExpressionAst, searchNestedScriptBlocks: true))
        {
            if (node is not MemberExpressionAst
                {
                    Expression: var receiver,
                    Member: StringConstantExpressionAst { StringConstantType: StringConstantType.BareWord } member
                } access || line > 0 && (GetStatement(node) is not { } statement ||
                    statement.StartLineNumber != line || statement.StartColumnNumber != column))
            {
                continue;
            }

            // The AST must agree with the exact receiver and operator spelling, including braces.
            var local = access.Static ? null : TryReadLocalReceiver(source, receiver);
            var memberOperator = access switch
            {
                { Static: false } when local is not null => access.NullConditional ? "?." : ".",
                { Static: true, NullConditional: false, Expression: TypeExpressionAst type }
                    when SignatureMetadataSafety.IsUnqualifiedType(type.TypeName) => "::",
                _ => null
            };
            var memberText = member.Extent.Text.AsSpan();
            if (memberOperator is not null && HasExactOperator(source, access, memberOperator) &&
                CommandSignatureContext.IsBareName(memberText) && memberText.SequenceEqual(member.Value))
            {
                yield return new(local, receiver.Extent.StartOffset, receiver.Extent.EndOffset,
                    member.Extent.StartOffset, member.Extent.EndOffset);
            }
        }
    }

    internal static ScriptBlockAst? ParseFrozenSource(string source) =>
        !source.Contains("#requires", StringComparison.OrdinalIgnoreCase) &&
        !CommandSignatureContext.MayDiscoverFromKeyword(source) &&
        !CommandSignatureContext.MayProbeAssembly(source, allowUnqualifiedTypeLists: true) &&
        CommandSignatureContext.ParseWithIsolatedDynamicKeywords(source, out _, out var errors) is { } script && errors.Length == 0
            ? script : null;

    internal static LocalReceiver? TryReadLocalReceiver(string source, ExpressionAst receiver)
    {
        Stack<StoredDebuggerAccess>? accesses = null;
        while (true)
        {
            switch (receiver)
                {
                case IndexExpressionAst { Index: ConstantExpressionAst { Value: int index } } subscript
                    when HasExactIndex(source, subscript):
                    (accesses ??= new()).Push(StoredDebuggerAccess.ForIndex(index));
                    receiver = subscript.Target;
                    break;
                case IndexExpressionAst { Index: StringConstantExpressionAst key } dictionary
                    when StoredDebuggerAccess.IsQuotedKey(key) && HasExactIndex(source, dictionary):
                    (accesses ??= new()).Push(StoredDebuggerAccess.ForKey(key.Value));
                    receiver = dictionary.Target;
                    break;
                case MemberExpressionAst { Static: false, Member: StringConstantExpressionAst member } access
                    when access.GetType() == typeof(MemberExpressionAst) && IsLiteralStoredMember(member) &&
                        HasExactOperator(source, access, access.NullConditional ? "?." : "."):
                    (accesses ??= new()).Push(StoredDebuggerAccess.ForMember(member.Value));
                    receiver = access.Expression;
                    break;
                case VariableExpressionAst { Splatted: false } variable when IsLiteralLocalReceiver(variable):
                    return new(variable.VariablePath.UserPath, accesses?.ToArray() ?? []);
                default:
                    return null;
            }
        }
    }

    private static bool HasExactIndex(string source, IndexExpressionAst subscript)
    {
        if (subscript.NullConditional)
        {
            return false;
        }
        var before = source.AsSpan(subscript.Target.Extent.EndOffset,
            subscript.Index.Extent.StartOffset - subscript.Target.Extent.EndOffset);
        var after = source.AsSpan(subscript.Index.Extent.EndOffset,
            subscript.Extent.EndOffset - subscript.Index.Extent.EndOffset);
        return !before.IsEmpty && before[0] == '[' && before[1..].Trim(" \t").IsEmpty &&
            !after.IsEmpty && after[^1] == ']' && after[..^1].Trim(" \t").IsEmpty;
    }

    private static bool HasExactOperator(string source, MemberExpressionAst access, string memberOperator) =>
        access.Member.Extent.StartOffset == access.Expression.Extent.EndOffset + memberOperator.Length &&
        source.AsSpan(access.Expression.Extent.EndOffset, memberOperator.Length).SequenceEqual(memberOperator);

    private static bool IsLiteralStoredMember(StringConstantExpressionAst member)
    {
        if (member.Value.Length == 0 || member.Value.Equals("PSObject", StringComparison.OrdinalIgnoreCase) ||
            member.Value.Equals("PSBase", StringComparison.OrdinalIgnoreCase) ||
            member.Value.Equals("PSAdapted", StringComparison.OrdinalIgnoreCase) ||
            member.Value.Equals("PSExtended", StringComparison.OrdinalIgnoreCase) ||
            member.Value.Equals("PSTypeNames", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var text = member.Extent.Text.AsSpan();
        return member.StringConstantType switch
        {
            StringConstantType.BareWord => CommandSignatureContext.IsBareName(text) && text.SequenceEqual(member.Value),
            StringConstantType.SingleQuoted => text.Length > 2 && text[0] == '\'' && text[^1] == '\'' &&
                text[1..^1].SequenceEqual(member.Value),
            StringConstantType.DoubleQuoted => text.Length > 2 && text[0] == '"' && text[^1] == '"' &&
                text[1..^1].SequenceEqual(member.Value),
            _ => false
        };
    }

    private static bool IsLiteralLocalReceiver(VariableExpressionAst receiver)
    {
        var path = receiver.VariablePath;
        var name = path.UserPath.AsSpan();
        if (!path.IsUnqualified && !(path.IsLocal && name.StartsWith("local:", StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }

        var localName = path.IsUnqualified ? name : name["local:".Length..];
        var text = receiver.Extent.Text.AsSpan();
        if (text.Length > 1 && text[0] == '$' && text[1..].SequenceEqual(name))
        {
            return CommandSignatureContext.IsBareName(localName);
        }

        return text.Length == name.Length + 3 && text[0] == '$' && text[1] == '{' && text[^1] == '}' &&
            text[2..^1].SequenceEqual(name) && IsBracedLocalName(localName);
    }

    private static bool IsBracedLocalName(ReadOnlySpan<char> name)
    {
        var hasIdentifierCharacter = false;
        foreach (var ch in name)
        {
            if (char.IsLetterOrDigit(ch) || ch == '_')
            {
                hasIdentifierCharacter = true;
            }
            else if (ch is not (' ' or '.' or '-'))
            {
                return false;
            }
        }
        return hasIdentifierCharacter;
    }

    internal static IScriptExtent? GetStatement(Ast member)
    {
        // Only accept direct expressions or arguments at the first pipeline element. An enclosing
        // assignment is the statement for its RHS, but a different pipeline element is not its start.
        if (member.Parent is not CommandBaseAst command ||
            command is CommandAst invocation && ReferenceEquals(invocation.CommandElements[0], member))
        {
            return null;
        }

        return GetCommandStatement(command);
    }

    internal static IScriptExtent? GetCommandStatement(CommandBaseAst command, bool allowPipelineSegment = false)
    {
        StatementAst statement = command;
        if (statement.Parent is PipelineAst pipeline)
        {
            if (!allowPipelineSegment && !ReferenceEquals(pipeline.PipelineElements[0], command))
            {
                return null;
            }
            statement = pipeline;
        }
        if (statement.Parent is AssignmentStatementAst assignment && ReferenceEquals(assignment.Right, statement))
        {
            statement = assignment;
        }

        return statement.Parent is NamedBlockAst or StatementBlockAst ? statement.Extent : null;
    }

    internal sealed record LocalReceiver(string Name, StoredDebuggerAccess[] Accesses);
    private readonly record struct MemberSlot(LocalReceiver? Local, int ReceiverStart, int ReceiverEnd, int Start, int End);
}
