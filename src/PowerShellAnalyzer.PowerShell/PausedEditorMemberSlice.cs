using System.Management.Automation.Language;

namespace PowerShellAnalyzer.PowerShell;

internal sealed class PausedEditorMemberSlice
{
    private PausedEditorMemberSlice(MemberSlot slot, int memberEnd)
    {
        ReceiverName = slot.Local?.Name;
        ReceiverIndexes = slot.Local?.Indexes ?? [];
        ReceiverStart = slot.ReceiverStart;
        MemberStart = slot.Start;
        MemberEnd = memberEnd;
    }

    internal string? ReceiverName { get; }
    internal IReadOnlyList<int> ReceiverIndexes { get; }
    internal int ReceiverStart { get; }
    internal int MemberStart { get; }
    internal int MemberEnd { get; }

    internal static PausedEditorMemberSlice? TryCreate(string source, int caret, int line, int column)
    {
        if ((uint)caret > (uint)source.Length)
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

    internal static PausedEditorMemberSlice? TryCreateOverlay(string frozenSource, string editorText, int caret, int line, int column)
    {
        if ((uint)caret > (uint)editorText.Length)
        {
            return null;
        }

        PausedEditorMemberSlice? match = null;
        var lengthDelta = editorText.Length - frozenSource.Length;
        foreach (var slot in FindSlots(frozenSource, line, column))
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

    private static IEnumerable<MemberSlot> FindSlots(string source, int line, int column)
    {
        if (line < 1 || column < 1 ||
            source.Contains("#requires", StringComparison.OrdinalIgnoreCase) ||
            CommandSignatureContext.MayDiscoverFromKeyword(source) ||
            CommandSignatureContext.MayProbeAssembly(source, allowUnqualifiedTypeLists: true) ||
            CommandSignatureContext.ParseWithIsolatedDynamicKeywords(source, out _, out var errors) is not { } script || errors.Length != 0)
        {
            yield break;
        }

        foreach (var node in script.FindAll(ast => ast is MemberExpressionAst, searchNestedScriptBlocks: true))
        {
            if (node is not MemberExpressionAst
                {
                    Expression: var receiver,
                    Member: StringConstantExpressionAst { StringConstantType: StringConstantType.BareWord } member
                } access ||
                GetStatement(node) is not { StartLineNumber: var startLine, StartColumnNumber: var startColumn } ||
                startLine != line || startColumn != column)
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
            if (memberOperator is not null && member.Extent.StartOffset == receiver.Extent.EndOffset + memberOperator.Length &&
                source.AsSpan(receiver.Extent.EndOffset, memberOperator.Length).SequenceEqual(memberOperator) &&
                CommandSignatureContext.IsBareName(memberText) && memberText.SequenceEqual(member.Value))
            {
                yield return new(local, receiver.Extent.StartOffset, member.Extent.StartOffset, member.Extent.EndOffset);
            }
        }
    }

    private static LocalReceiver? TryReadLocalReceiver(string source, ExpressionAst receiver)
    {
        Stack<int>? indexes = null;
        while (receiver is IndexExpressionAst subscript)
        {
            if (subscript is not
                {
                    NullConditional: false, Target: var target,
                    Index: ConstantExpressionAst { Value: int index } number
                })
            {
                return null;
            }
            var before = source.AsSpan(target.Extent.EndOffset, number.Extent.StartOffset - target.Extent.EndOffset);
            var after = source.AsSpan(number.Extent.EndOffset, subscript.Extent.EndOffset - number.Extent.EndOffset);
            if (before.IsEmpty || before[0] != '[' || !before[1..].Trim(" \t").IsEmpty ||
                after.IsEmpty || after[^1] != ']' || !after[..^1].Trim(" \t").IsEmpty)
            {
                return null;
            }
            (indexes ??= new()).Push(index);
            receiver = target;
        }

        return receiver is VariableExpressionAst { Splatted: false } variable && IsLiteralLocalReceiver(variable)
            ? new(variable.VariablePath.UserPath, indexes?.ToArray() ?? []) : null;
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

    private static IScriptExtent? GetStatement(Ast member)
    {
        // Only accept direct expressions or arguments at the first pipeline element. An enclosing
        // assignment is the statement for its RHS, but a different pipeline element is not its start.
        if (member.Parent is not CommandBaseAst command ||
            command is CommandAst invocation && ReferenceEquals(invocation.CommandElements[0], member))
        {
            return null;
        }

        StatementAst statement = command;
        if (statement.Parent is PipelineAst pipeline)
        {
            if (!ReferenceEquals(pipeline.PipelineElements[0], command))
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

    private sealed record LocalReceiver(string Name, int[] Indexes);
    private readonly record struct MemberSlot(LocalReceiver? Local, int ReceiverStart, int Start, int End);
}
