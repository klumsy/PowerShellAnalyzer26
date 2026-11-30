using System.Management.Automation.Language;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Application.Services;

namespace PowerShellAnalyzer.PowerShell;

internal static class NamedArgumentCompletionBoundary
{
    private const int MaximumSourceChars = 32_768;
    private const int MaximumCandidateChars = 4_096;
    private const string ProbePrefix = "Write-Output -InputObject ";
    private const string ProbeParameter = "-PSAPreserved";

    public static void MarkInsertions(string source, int caret, CompletionItem[] rows, CancellationToken cancellationToken)
    {
        if (source.Length > MaximumSourceChars || caret <= 0 || caret >= source.Length ||
            source[caret - 1] is not (' ' or '\t' or ':') || char.IsWhiteSpace(source[caret]) ||
            !rows.Any(IsInsertion))
        {
            return;
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (PowerShellScriptParseService.ParseGuardedEditorSource(source, out var tokens, out var errors) is not { } script ||
            tokens.FirstOrDefault(token => token.Extent.StartOffset == caret) is not { } nextToken)
        {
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
            row.ReplacementIndex == caret && row.ReplacementLength == 0 &&
            row.Kind is CompletionKind.ParameterValue or CompletionKind.Property or CompletionKind.ProviderItem or
                CompletionKind.ProviderContainer;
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
            return attached && argument.Extent.StartOffset == caret ? Boundary.Occupied : Boundary.None;
        }

        if (parameter.Extent.EndOffset > caret)
        {
            return Boundary.None;
        }

        var index = command.CommandElements.IndexOf(parameter) + 1;
        var nextElement = index < command.CommandElements.Count ? command.CommandElements[index] : null;
        if (nextToken.Kind is TokenKind.Comment or TokenKind.Redirection or TokenKind.LineContinuation)
        {
            return nextElement is ExpressionAst ? Boundary.Occupied : Boundary.Separate;
        }

        return nextElement?.Extent.StartOffset == caret
            ? nextElement switch
            {
                CommandParameterAst when nextToken.Kind == TokenKind.Parameter => Boundary.Separate,
                ExpressionAst => Boundary.Occupied,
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
        var probe = ProbePrefix + insertion + ProbeParameter;
        return PowerShellScriptParseService.ParseGuardedEditorSource(probe, out _, out var errors) is { } script &&
            errors.Length == 0 &&
            script.EndBlock?.Statements is [PipelineAst { PipelineElements: [CommandAst command] }] &&
            command.CommandElements is [_, CommandParameterAst, ExpressionAst, CommandParameterAst marker] &&
            marker.Extent.StartOffset == ProbePrefix.Length + insertion.Length;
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
        Occupied
    }
}
