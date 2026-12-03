using System.Management.Automation.Language;

namespace PowerShellAnalyzer.PowerShell;

internal sealed record PausedCommandSlot(CommandSignatureContext Context, int Start, int Length, string Prefix, bool IsParameter)
{
    internal DotSourcedLiteralValues.ValueSite? Value { get; init; }

    public static PausedCommandSlot? Find(string text, int caret, ScriptBlockAst? syntax = null, Token[]? tokens = null,
        ParseError[]? errors = null)
    {
        if (text.Length is 0 or > 32_768 || (uint)caret > (uint)text.Length)
            return null;
        syntax ??= CommandSignatureContext.ParseWithoutDiscovery(text, out tokens, out errors);
        if (syntax is null || tokens is null || errors is null || SignatureTokenStream.IsInComment(tokens, caret) ||
            CommandSignatureContext.FindCommand(text, caret, includeDraft: false, syntax, tokens, errors) is not { } context)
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
        if (!CanCompleteValue(context.Command))
            return null;
        var value = errors.Length == 0
            ? DotSourcedLiteralValues.FindValueSite(text, caret, syntax, tokens, context.Command, elements[0], []) : null;
        value ??= DraftArgumentBinding.FindEmptyNamedArgument(text, caret, syntax, tokens, errors) is { } empty &&
            ReferenceEquals(empty.Parent, context.Command) && !tokens.Any(token => token.Kind == TokenKind.Comment &&
                token.Extent.StartOffset == caret) ? new(caret, 0, string.Empty, '\0', null, null, empty) : null;
        return value is null ? null : ArgumentValue(context, value);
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
            if (!CanCompleteValue(command)) continue;
            if (delta > 0 && MatchAppendedValue(context) is { } appendedValue && !Keep(appendedValue)) return null;
            foreach (var literal in command.FindAll(static ast => ast is StringConstantExpressionAst, false).OfType<StringConstantExpressionAst>())
            {
                var start = literal.Extent.StartOffset;
                var end = literal.Extent.EndOffset;
                if (!MatchSpan(start, end, out var draftEnd) || draftEnd - start > 256 ||
                    DotSourcedLiteralValues.ReadLiteralSite(frozen, end, command, literal) is not { } original ||
                    !TryReadValuePrefix(draft.AsSpan(start, draftEnd - start), caret - start, out var prefix, out var quote))
                    continue;
                if (!Keep(ArgumentValue(context, original with { Start = start, Length = draftEnd - start, Prefix = prefix, Quote = quote })))
                    return null;
            }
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

        PausedCommandSlot? MatchAppendedValue(CommandSignatureContext context)
        {
            var command = context.Command;
            var start = command.Extent.StartOffset;
            var end = command.CommandElements[^1].Extent.EndOffset;
            if (delta > 256 || !MatchSpan(end, end, out var draftEnd) || draft[end] is not (' ' or '\t') ||
                draft.AsSpan(end, delta).ContainsAny('\r', '\n') ||
                Find(draft[start..draftEnd], caret - start) is not { Value: { } value, Context.Command: { } candidate } ||
                candidate.Extent.StartOffset != 0)
                return null;

            // Only one final named argument and its literal may be appended. The
            // candidate AST is relative to this command; only the edit span is rebased.
            var elements = candidate.CommandElements;
            if (!draft.AsSpan(start + elements[^1].Extent.EndOffset, draftEnd - start - elements[^1].Extent.EndOffset)
                .Trim(" \t").IsEmpty)
                return null;

            var originalCount = command.CommandElements.Count;
            var isNewNamedArgument = elements.Count == originalCount + 1 &&
                elements[^1] is CommandParameterAst named && named.Extent.StartOffset >= end - start &&
                (ReferenceEquals(named.Argument, value.Argument) && value.Argument is StringConstantExpressionAst ||
                    ReferenceEquals(named, value.EmptyParameter));
            var isNewSeparatedArgument = elements.Count == originalCount + 2 &&
                elements[^2] is CommandParameterAst { Argument: null } separate &&
                separate.Extent.StartOffset >= end - start && ReferenceEquals(value.Value, elements[^1]);
            var fillsExistingParameter =
                elements.Count == originalCount + 1 && command.CommandElements[^1] is CommandParameterAst { Argument: null } waiting &&
                elements[^2] is CommandParameterAst { Argument: null } filled && filled.Extent.StartOffset == waiting.Extent.StartOffset - start &&
                ReferenceEquals(value.Value, elements[^1]);
            return isNewNamedArgument || isNewSeparatedArgument || fillsExistingParameter
                ? ArgumentValue(context with { Command = candidate }, value with { Start = value.Start + start }) : null;
        }
    }

    private static PausedCommandSlot Parameter(CommandSignatureContext context, int start, int length, string prefix) =>
        new(context with { CompletionParameterStart = start }, start, length, prefix, true);

    private static PausedCommandSlot ArgumentValue(CommandSignatureContext context, DotSourcedLiteralValues.ValueSite value) =>
        new(context, value.Start, value.Length, value.Prefix, false) { Value = value };

    private static bool CanCompleteValue(CommandAst command) =>
        command.InvocationOperator == TokenKind.Unknown &&
        command.CommandElements[0] is StringConstantExpressionAst { StringConstantType: StringConstantType.BareWord } name &&
        name.Extent.Text == name.Value && !EditorDraftScope.HasUncertainParameters(command);

    private static bool TryReadValuePrefix(ReadOnlySpan<char> text, int caret, out string prefix, out char quote)
    {
        prefix = string.Empty;
        quote = '\0';
        if (text.IsEmpty) return true;
        if (text[0] is '\'' or '"')
        {
            if (caret == 0 || text.Length < 2 || text[^1] != text[0]) return false;
            quote = text[0];
            foreach (var ch in text[1..^1])
                if (ch == quote || char.IsControl(ch) || ch is '\u2018' or '\u2019' or '\u201c' or '\u201d' ||
                    quote == '"' && ch is '$' or '`') return false;
            prefix = text[1..Math.Min(caret, text.Length - 1)].ToString();
            return true;
        }
        if (!char.IsAsciiLetter(text[0]) || !CommandSignatureContext.IsBareName(text)) return false;
        prefix = text[..caret].ToString();
        return true;
    }

    private static int ParameterEnd(CommandParameterAst parameter)
    {
        var extent = parameter.Extent;
        var colon = extent.Text.IndexOf(':');
        return colon < 0 ? extent.EndOffset : extent.StartOffset + colon;
    }

    private static bool IsParameterWord(ReadOnlySpan<char> word) => word.Length is > 0 and <= 256 && word[0] == '-' &&
        (word.Length == 1 || CommandSignatureContext.IsBareName(word[1..]));
}
