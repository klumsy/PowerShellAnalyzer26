using System.Management.Automation.Language;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Application.Services;

namespace PowerShellAnalyzer.PowerShell;

internal static class NamedArgumentCompletionBoundary
{
    private const int MaximumSourceChars = 32_768;
    private const int MaximumCandidateChars = 4_096;
    private const string ProbePrefix = "Write-Output -InputObject ";
    private const string AttachedProbePrefix = "Write-Output -InputObject:";
    private const string ProbeArrayHead = "'PsaHead'";
    private const string ProbeParameter = "-PSAPreserved";

    public static void MarkInsertions(string source, int caret, CompletionItem[] rows, CancellationToken cancellationToken)
    {
        if (source.Length > MaximumSourceChars || caret <= 0 || caret >= source.Length || char.IsWhiteSpace(source[caret]))
        {
            return;
        }

        var commaEnd = caret;
        var couldStartMarker = source[caret] is '#' or '<' or '>' or '*' or >= '0' and <= '9';
        if (couldStartMarker)
        {
            while (commaEnd > 0 && source[commaEnd - 1] is ' ' or '\t')
            {
                commaEnd--;
            }
        }
        var mayTouchArrayMarker = couldStartMarker && commaEnd > 0 && source[commaEnd - 1] == ',';
        if ((!mayTouchArrayMarker && source[caret - 1] is not (' ' or '\t' or ':')) || !rows.Any(IsInsertion))
        {
            return;
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (PowerShellScriptParseService.ParseGuardedEditorSource(source, out var tokens, out var errors) is not { } script ||
            FindTokenAt(tokens, caret) is not { } nextToken)
        {
            return;
        }

        if (mayTouchArrayMarker && nextToken.Kind is TokenKind.Comment or TokenKind.Redirection &&
            FindTokenAt(tokens, commaEnd - 1) is { Kind: TokenKind.Comma } comma && comma.Extent.EndOffset == commaEnd)
        {
            var arrayBoundary = FindArrayInsertionBoundary(script, source, commaEnd, nextToken, errors, out var attached);
            if (arrayBoundary != Boundary.None)
            {
                // Prove the boundary with a token of the same kind, not the user's comment or output path.
                var marker = nextToken.Kind == TokenKind.Redirection ? nextToken.Extent.Text
                    : source[caret] == '#' ? "# psa" : "<# psa #>";
                var tail = nextToken.Kind == TokenKind.Redirection && !marker.Contains('&') ? marker + " 'psa'" : marker;
                for (var i = 0; i < rows.Length; i++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (IsInsertion(rows[i]))
                    {
                        rows[i] = arrayBoundary == Boundary.Block ? rows[i] with { BlocksNamedArgumentInsertion = true }
                            : ProtectBoundary(rows[i], caret, 0, source[caret], attached, arrayElement: true,
                                tail, nextToken.Kind, marker.Length);
                    }
                }
            }
            return;
        }

        // Use the original command syntax, not the SDK's synthetic empty argument at the caret.
        var boundary = Boundary.None;
        script.Find(node => node is CommandParameterAst { Parent: CommandAst command } parameter &&
            (boundary = FindBoundary(parameter, command, source, caret, nextToken, errors)) != Boundary.None,
            searchNestedScriptBlocks: true);
        if (boundary == Boundary.None)
        {
            return;
        }

        cancellationToken.ThrowIfCancellationRequested();
        for (var i = 0; i < rows.Length; i++)
        {
            if (IsInsertion(rows[i]))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var separated = rows[i] with { SeparateFollowingArgument = true };
                rows[i] = boundary == Boundary.Separate && PreservesArgumentBoundary(separated, caret, source[caret])
                    ? separated
                    : rows[i] with { BlocksNamedArgumentInsertion = true };
            }
        }

        bool IsInsertion(CompletionItem row) =>
            row.ReplacementIndex == caret && row.ReplacementLength == 0 && IsValueCandidate(row);
    }

    private static Boundary FindArrayInsertionBoundary(ScriptBlockAst script, string source, int commaEnd, Token marker,
        ParseError[] errors, out bool attached)
    {
        attached = false;
        var markerEnd = marker.Extent.EndOffset;
        if (marker.Kind == TokenKind.Comment && script.Find(node => node is ArrayLiteralAst array && IsCommandValue(array) &&
                array.Elements.Count > 1 && array.Extent.StartOffset < commaEnd && markerEnd <= array.Extent.EndOffset &&
                Enumerable.Range(1, array.Elements.Count - 1).Any(i =>
                    BeforeComma(array.Elements[i - 1]) && array.Elements[i].Extent.StartOffset >= markerEnd),
                searchNestedScriptBlocks: true) is not null)
        {
            return Boundary.Block;
        }

        var missingElement = errors.FirstOrDefault(error => error.ErrorId == "MissingExpression" &&
            error.Extent.StartOffset == commaEnd && error.Extent.EndOffset == commaEnd);
        if (missingElement is not null &&
            script.Find(node => node is ErrorExpressionAst { NestedAst.Count: > 0 } missing && IsCommandValue(missing) &&
                missing.Extent.EndOffset == commaEnd && missing.NestedAst[^1] is ExpressionAst last && BeforeComma(last),
                searchNestedScriptBlocks: true) is ErrorExpressionAst arrayEnd)
        {
            if (errors.Any(error => !ReferenceEquals(error, missingElement) && error.Extent.EndOffset >= arrayEnd.Extent.StartOffset &&
                    error.Extent.StartOffset <= commaEnd))
            {
                return Boundary.Block;
            }
            attached = arrayEnd.Parent is CommandParameterAst;
            return Boundary.Separate;
        }

        return Boundary.None;

        bool BeforeComma(ExpressionAst element) => element.Extent.EndOffset < commaEnd &&
            source.AsSpan(element.Extent.EndOffset, commaEnd - 1 - element.Extent.EndOffset).IndexOfAnyExcept(' ', '\t') < 0;

        static bool IsCommandValue(ExpressionAst element) =>
            element.Parent is CommandAst command && command.CommandElements.IndexOf(element) > 0 ||
            element.Parent is CommandParameterAst { Parent: CommandAst } parameter && ReferenceEquals(parameter.Argument, element);
    }

    public static void MarkReplacements(string source, int caret, CompletionItem[] rows, CancellationToken cancellationToken)
    {
        if (source.Length > MaximumSourceChars || !rows.Any(CouldTouchFollowingToken))
        {
            return;
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (PowerShellScriptParseService.ParseGuardedEditorSource(source, out var tokens, out var errors) is not { } script)
        {
            return;
        }

        // Prove a whole command value (or final quoted array element) and a separate token
        // at the far end of the SDK span. The caret can be anywhere inside the value.
        var groups = rows.Select((row, index) => (row, index)).Where(item => CouldTouchFollowingToken(item.row))
            .GroupBy(item => (item.row.ReplacementIndex, item.row.ReplacementLength));
        foreach (var group in groups)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var (start, length) = group.Key;
            var end = start + length;
            var marker = FindTokenAt(tokens, end);
            if (marker is null || !IsReplacementMarker(marker) || marker.Extent.EndOffset - end > MaximumCandidateChars ||
                errors.Any(error => error.Extent.StartOffset <= end && error.Extent.EndOffset >= start) ||
                script.Find(node => node is ExpressionAst value && value.Extent.StartOffset == start &&
                    value.Extent.EndOffset == end && IsReplacementArgument(value, source, tokens, errors, marker.Kind),
                    searchNestedScriptBlocks: true) is not ExpressionAst original)
            {
                continue;
            }

            var array = original.Parent as ArrayLiteralAst;
            var attached = (array ?? original).Parent is CommandParameterAst;
            var markerText = marker.Extent.Text;
            var tail = markerText + (marker.Kind switch
            {
                TokenKind.Parameter when markerText.EndsWith(':') => " 1",
                TokenKind.Redirection when !markerText.Contains('&') => " 'psa'",
                TokenKind.LineContinuation => ProbeParameter,
                TokenKind.Generic => " -PSAPreserved",
                _ => string.Empty
            });

            foreach (var (row, index) in group)
            {
                cancellationToken.ThrowIfCancellationRequested();
                rows[index] = ProtectBoundary(row, start, length, source[end], attached, array is not null, tail,
                    marker.Kind, markerText.Length);
            }
        }

        bool CouldTouchFollowingToken(CompletionItem row) =>
            row.ReplacementIndex >= 0 && row.ReplacementIndex <= caret &&
            row.ReplacementLength > 0 && row.ReplacementLength < source.Length - row.ReplacementIndex &&
            row.ReplacementIndex + row.ReplacementLength >= caret &&
            source[row.ReplacementIndex + row.ReplacementLength] is '-' or '\u2013' or '\u2014' or '\u2015'
                or '#' or '<' or '>' or '`' or '*' or >= '0' and <= '9' &&
            IsValueCandidate(row);
    }

    private static CompletionItem ProtectBoundary(CompletionItem row, int start, int length, char following,
        bool attached, bool arrayElement, string tail, TokenKind marker, int markerLength)
    {
        var raw = CompletionInsertion.Plan(row, start, length, following).Text;
        if (PreservesReplacementBoundary(raw, attached, arrayElement, tail, marker, markerLength))
        {
            return row;
        }

        var spaced = row with { SeparateFollowingArgument = true };
        var replacement = CompletionInsertion.Plan(spaced, start, length, following).Text;
        return raw != replacement && PreservesReplacementBoundary(replacement, attached, arrayElement, tail, marker, markerLength)
            ? spaced
            : row with { BlocksNamedArgumentInsertion = true };
    }

    private static bool IsValueCandidate(CompletionItem row) =>
        row.Kind is CompletionKind.ParameterValue or CompletionKind.Property or CompletionKind.ProviderItem or
            CompletionKind.ProviderContainer;

    private static bool IsReplacementMarker(Token token) =>
        token.Kind is TokenKind.Parameter or TokenKind.MinusMinus or TokenKind.Comment or TokenKind.Redirection or
            TokenKind.LineContinuation || IsStopParsing(token);

    private static bool IsStopParsing(Token token) => token.Kind == TokenKind.Generic && token.Extent.Text == "--%";

    private static Token? FindTokenAt(IEnumerable<Token> tokens, int offset)
    {
        foreach (var token in tokens)
        {
            if (token.Extent.StartOffset == offset)
            {
                return token;
            }
            if (token.Extent.StartOffset < offset && offset < token.Extent.EndOffset &&
                token is StringExpandableToken { NestedTokens: { } nested } && FindTokenAt(nested, offset) is { } match)
            {
                return match;
            }
        }

        return null;
    }

    private static bool IsReplacementArgument(ExpressionAst value, string source, Token[] tokens, ParseError[] errors, TokenKind marker)
    {
        var argument = value;
        var end = value.Extent.EndOffset;
        if (value.Parent is ArrayLiteralAst array)
        {
            if (!IsFinalQuotedElement(value, array, source, tokens) ||
                errors.Any(error => error.Extent.StartOffset <= end && error.Extent.EndOffset >= array.Extent.StartOffset))
            {
                return false;
            }
            argument = array;
        }

        var element = argument.Parent is CommandParameterAst parameter && ReferenceEquals(parameter.Argument, argument)
            ? (CommandElementAst)parameter : argument;
        if (element.Parent is not CommandAst command)
        {
            return false;
        }

        var index = command.CommandElements.IndexOf(element);
        var next = index + 1;
        return index > 0 &&
            (marker is not (TokenKind.Parameter or TokenKind.MinusMinus) ||
                next < command.CommandElements.Count && command.CommandElements[next] is CommandParameterAst following &&
                following.Extent.StartOffset == end);
    }

    private static bool IsFinalQuotedElement(ExpressionAst value, ArrayLiteralAst array, string source, Token[] tokens)
    {
        if (value is not StringConstantExpressionAst { StringConstantType: StringConstantType.SingleQuoted or StringConstantType.DoubleQuoted } ||
            array.Elements.Count < 2 || !ReferenceEquals(array.Elements[^1], value) || array.Extent.EndOffset != value.Extent.EndOffset)
        {
            return false;
        }

        var start = value.Extent.StartOffset;
        var previousEnd = array.Elements[^2].Extent.EndOffset;
        if (previousEnd >= start)
        {
            return false;
        }

        // A real comma and horizontal trivia give the last element the same lexical
        // boundary as the fixed probe; do not copy the earlier expressions into it.
        var gap = source.AsSpan(previousEnd, start - previousEnd).TrimStart(" \t");
        return gap.TrimEnd(" \t") is [','] && FindTokenAt(tokens, start - gap.Length) is { Kind: TokenKind.Comma };
    }

    private static bool PreservesReplacementBoundary(string replacement, bool attached, bool arrayElement, string tail, TokenKind marker,
        int markerLength)
    {
        if (replacement.Length > MaximumCandidateChars)
        {
            return false;
        }

        replacement = MaskClosedSingleQuotedProbeLiteral(replacement);
        var argumentPrefix = attached ? AttachedProbePrefix : ProbePrefix;
        var prefix = arrayElement ? argumentPrefix + ProbeArrayHead + "," : argumentPrefix;
        var markerStart = prefix.Length + replacement.Length;
        if (PowerShellScriptParseService.ParseGuardedEditorSource(prefix + replacement + tail, out var tokens, out var errors)
                is not { EndBlock.Statements: [PipelineAst { PipelineElements: [CommandAst command] }] } ||
            errors.Length != 0 || !tokens.Any(token => token.Kind == marker && token.Extent.StartOffset == markerStart &&
                token.Extent.EndOffset == markerStart + markerLength))
        {
            return false;
        }

        var before = command.CommandElements.TakeWhile(element => element.Extent.StartOffset < markerStart).ToArray();
        var argument = attached
            ? before is [_, CommandParameterAst { Argument: { } attachedValue }] ? attachedValue : null
            : before is [_, CommandParameterAst, ExpressionAst separateValue] ? separateValue : null;
        if (arrayElement)
        {
            if (argument is not ArrayLiteralAst { Elements: [StringConstantExpressionAst head, var last] } ||
                head.Extent.StartOffset != argumentPrefix.Length || head.Extent.EndOffset != prefix.Length - 1)
            {
                return false;
            }
            argument = last;
        }

        return argument is not null && argument.Extent.StartOffset >= prefix.Length && argument.Extent.EndOffset <= markerStart &&
            replacement.AsSpan(0, argument.Extent.StartOffset - prefix.Length).IndexOfAnyExcept(' ', '\t') < 0 &&
            replacement.AsSpan(argument.Extent.EndOffset - prefix.Length).IndexOfAnyExcept(' ', '\t') < 0;
    }

    private static Boundary FindBoundary(CommandParameterAst parameter, CommandAst command, string source, int caret,
        Token nextToken, ParseError[] errors)
    {
        var start = parameter.Extent.StartOffset;
        var nameEnd = start + 1 + parameter.ParameterName.Length;
        if (nameEnd >= caret || !source.AsSpan(start + 1, parameter.ParameterName.Length).SequenceEqual(parameter.ParameterName))
        {
            return Boundary.None;
        }

        var attached = source[nameEnd] == ':';
        var parameterEnd = nameEnd + (attached ? 1 : 0);
        if (source.AsSpan(parameterEnd, caret - parameterEnd).IndexOfAnyExcept(' ', '\t') >= 0 ||
            errors.Any(error => error.Extent.StartOffset <= caret && error.Extent.EndOffset >= start &&
                !(attached && error.ErrorId == "ParameterRequiresArgument" &&
                    error.Extent.StartOffset == parameterEnd && error.Extent.EndOffset == parameterEnd)))
        {
            return Boundary.None;
        }

        if (parameter.Argument is { } argument)
        {
            return attached && argument.Extent.StartOffset == caret ? Boundary.Block : Boundary.None;
        }

        if (parameter.Extent.EndOffset > caret)
        {
            return Boundary.None;
        }

        var index = command.CommandElements.IndexOf(parameter) + 1;
        var nextElement = index < command.CommandElements.Count ? command.CommandElements[index] : null;
        if (nextToken.Kind is TokenKind.Comment or TokenKind.Redirection or TokenKind.LineContinuation)
        {
            return nextElement is ExpressionAst ? Boundary.Block : Boundary.Separate;
        }

        return nextElement?.Extent.StartOffset == caret
            ? nextElement switch
            {
                CommandParameterAst when nextToken.Kind is TokenKind.Parameter or TokenKind.MinusMinus => Boundary.Separate,
                ExpressionAst when IsStopParsing(nextToken) => Boundary.Separate,
                ExpressionAst => Boundary.Block,
                _ => Boundary.None
            }
            : Boundary.None;
    }

    private static bool PreservesArgumentBoundary(CompletionItem separated, int caret, char followingCharacter)
    {
        var insertion = CompletionInsertion.Plan(separated, caret, 0, followingCharacter).Text;
        if (insertion.Length > MaximumCandidateChars)
        {
            return false;
        }

        // Most native enum, property and file rows are single bare values.
        var word = insertion.AsSpan().Trim(" \t");
        if (!word.IsEmpty && (char.IsLetterOrDigit(word[0]) || word[0] is '_' or '.' or '/' or '\\') &&
            IsBareWord(word))
        {
            return true;
        }

        // Custom completers can return arbitrary text. A separator is not enough after a comma,
        // open quote or escape. Parse only an inert stand-in with the effective insertion text.
        insertion = MaskClosedSingleQuotedProbeLiteral(insertion);
        var probe = ProbePrefix + insertion + ProbeParameter;
        return PowerShellScriptParseService.ParseGuardedEditorSource(probe, out _, out var errors) is { } script &&
            errors.Length == 0 &&
            script.EndBlock?.Statements is [PipelineAst { PipelineElements: [CommandAst command] }] &&
            command.CommandElements is [_, CommandParameterAst, ExpressionAst, CommandParameterAst marker] &&
            marker.Extent.StartOffset == ProbePrefix.Length + insertion.Length;
    }

    private static string MaskClosedSingleQuotedProbeLiteral(string text)
    {
        // The guard rejects discovery keywords even in strings. Hide the contents only
        // after proving one closed, non-expanding token; never relax the guard for a draft.
        var trimmedStart = text.AsSpan().TrimStart(" \t");
        var literal = trimmedStart.TrimEnd(" \t");
        if (literal is not ['\'', .., '\''] || literal.Length < 2)
        {
            return text;
        }

        for (var i = 1; i < literal.Length - 1; i++)
        {
            if (literal[i] is '\0' or '\r' or '\n' or >= '\u2018' and <= '\u201b')
            {
                return text;
            }
            if (literal[i] == '\'' && (++i >= literal.Length - 1 || literal[i] != '\''))
            {
                return text;
            }
        }

        var start = text.Length - trimmedStart.Length;
        return string.Concat(text.AsSpan(0, start), "'psa'", text.AsSpan(start + literal.Length));
    }

    private static bool IsBareWord(ReadOnlySpan<char> word)
    {
        foreach (var character in word)
        {
            if (!char.IsLetterOrDigit(character) &&
                character is not ('_' or '-' or '.' or '/' or '\\' or ':' or '+' or '%' or '*' or '?'))
            {
                return false;
            }
        }
        return true;
    }

    private enum Boundary
    {
        None,
        Separate,
        Block
    }
}
