using System.Management.Automation.Language;

namespace PowerShellAnalyzer.PowerShell;

internal sealed record PausedCommandSlot(CommandSignatureContext Context, int Start, int Length, string Prefix, bool IsParameter)
{
    public static PausedCommandSlot? Find(string text, int caret)
    {
        if (text.Length is 0 or > 32_768 || (uint)caret > (uint)text.Length ||
            !CommandSignatureContext.CanParseWithoutDiscovery(text) ||
            CommandSignatureContext.Find(text, caret, includeDraft: false) is not { } context)
            return null;

        var elements = context.Command.CommandElements;
        var first = elements[0].Extent;
        if (elements[0] is StringConstantExpressionAst { StringConstantType: StringConstantType.BareWord } &&
            first.StartOffset < caret && caret <= first.EndOffset)
            return new(context, first.StartOffset, first.EndOffset - first.StartOffset, text[first.StartOffset..caret], false);

        foreach (var argument in elements.Skip(1))
        {
            if (argument.Extent.StartOffset >= caret) break;
            var start = argument.Extent.StartOffset;
            if (argument.Extent.Text == "--") break;
            if (argument is not CommandParameterAst &&
                argument is not StringConstantExpressionAst { StringConstantType: StringConstantType.BareWord, Value: "-" })
                continue;

            var end = argument.Extent.EndOffset;
            var colon = text.AsSpan(start, end - start).IndexOf(':');
            if (colon >= 0) end = start + colon;
            if (caret <= end && text[start] == '-')
                return Parameter(context, start, end - start, text[(start + 1)..caret]);
        }
        return null;
    }

    internal static PausedCommandSlot? TryCreateOverlay(ScriptBlockAst script, string frozen, string draft, int caret, int line, int column)
    {
        if ((uint)caret > (uint)draft.Length || line < 1 || column < 1) return null;

        var delta = draft.Length - frozen.Length;
        PausedCommandSlot? slot = null;
        foreach (var command in script.FindAll(static ast => ast is CommandAst, searchNestedScriptBlocks: true).OfType<CommandAst>())
        {
            if (PausedEditorMemberSlice.GetCommandStatement(command, allowPipelineSegment: true) is not { } statement ||
                (statement.StartLineNumber != line || statement.StartColumnNumber != column) &&
                (command.Extent.StartLineNumber != line || command.Extent.StartColumnNumber != column) ||
                command.InvocationOperator == TokenKind.Dot || command.CommandElements[0] is not StringConstantExpressionAst
                { StringConstantType: StringConstantType.BareWord } name || name.Extent.Text != name.Value ||
                !CommandSignatureContext.IsCommandName(name.Value))
                continue;

            var context = new CommandSignatureContext(name.Value, command, caret, null, null);
            if (!Keep(MatchName(context, name.Extent))) return null;

            var endOfParameters = false;
            foreach (var argument in command.CommandElements.Skip(1))
            {
                if (argument.Extent.Text is "--" or "--%")
                {
                    endOfParameters = true;
                    break;
                }

                if (argument is CommandParameterAst named)
                {
                    var start = named.Extent.StartOffset;
                    var end = ParameterEnd(named);
                    if (!MatchSpan(start, end, out var draftEnd) || caret <= start || !IsParameterWord(draft.AsSpan(start, draftEnd - start)))
                        continue;
                    if (!Keep(Parameter(context, start, draftEnd - start, draft[(start + 1)..caret]))) return null;
                }
            }

            if (!endOfParameters && delta > 0 && MatchAppendedParameter(context) is { } appended && !Keep(appended)) return null;
        }
        return slot;

        bool Keep(PausedCommandSlot? candidate)
        {
            if (candidate is null) return true;
            if (slot is not null) return false;
            slot = candidate;
            return true;
        }

        bool MatchSpan(int start, int end, out int draftEnd)
        {
            draftEnd = end + delta;
            // Only the candidate token may differ from the captured source.
            return start <= caret && caret <= draftEnd &&
                draft.AsSpan(0, start).SequenceEqual(frozen.AsSpan(0, start)) &&
                draft.AsSpan(draftEnd).SequenceEqual(frozen.AsSpan(end));
        }

        PausedCommandSlot? MatchName(CommandSignatureContext context, IScriptExtent extent)
        {
            var start = extent.StartOffset;
            if (!MatchSpan(start, extent.EndOffset, out var end) || end - start > 256) return null;
            var name = draft[start..end];
            return name.Length == 0 || CommandSignatureContext.IsCommandName(name) ||
                name.EndsWith('\\') && CommandSignatureContext.IsCommandName(name + "a")
                ? new(context, start, end - start, draft[start..caret], false) : null;
        }

        PausedCommandSlot? MatchAppendedParameter(CommandSignatureContext context)
        {
            // Append in the original argument list, before a comment, redirection or next pipeline element.
            var end = context.Command.CommandElements[^1].Extent.EndOffset;
            if (delta > 256 || !MatchSpan(end, end, out var draftEnd)) return null;
            var inserted = draft.AsSpan(end, delta);
            var word = inserted.TrimStart(" \t");
            var start = draftEnd - word.Length;
            return start > end && caret > start && IsParameterWord(word)
                ? Parameter(context, start, word.Length, draft[(start + 1)..caret]) : null;
        }
    }

    private static PausedCommandSlot Parameter(CommandSignatureContext context, int start, int length, string prefix) =>
        new(context with { CompletionParameterStart = start }, start, length, prefix, true);

    private static int ParameterEnd(CommandParameterAst parameter)
    {
        var extent = parameter.Extent;
        var colon = extent.Text.IndexOf(':');
        return colon < 0 ? extent.EndOffset : extent.StartOffset + colon;
    }

    private static bool IsParameterWord(ReadOnlySpan<char> word) => word.Length is > 0 and <= 256 && word[0] == '-' &&
        (word.Length == 1 || CommandSignatureContext.IsBareName(word[1..]));
}
