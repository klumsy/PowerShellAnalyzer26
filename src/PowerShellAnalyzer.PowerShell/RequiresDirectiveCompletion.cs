using System.Management.Automation.Language;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.PowerShell;

internal static class RequiresDirectiveCompletion
{
    private const string Directive = "#requires";
    private const string EditionFlag = "-PSEdition";
    private static readonly StringComparer IgnoreCase = StringComparer.OrdinalIgnoreCase;

    public static bool? CheckTrigger(string source, int caret)
    {
        if (FindHeader(source, caret) is not { } comment)
        {
            return null;
        }
        // A declined header must not fall through to the editor's general passive parser.
        var typed = source[caret - 1];
        return (typed is '-' or ' ' || char.IsAsciiLetter(typed)) && TryFindSlot(source, caret, comment) is { } slot && (typed != ' ' ||
            slot.IsEdition && slot.Start == caret && slot.End == caret && caret > 1 && !IsSpace(source[caret - 2]));
    }

    public static CompletionItem[]? Complete(string source, int caret, Func<string, int, CompletionItem[]> complete)
    {
        if (FindHeader(source, caret) is not { } comment || TryFindSlot(source, caret, comment) is not { } slot)
        {
            return null;
        }

        // PowerShell uses the prefix span for comment completions. Keep its order and metadata,
        // but replace the proven whole word; do not feed the rest of the draft to this query.
        var prefix = source[slot.CommentStart..caret];
        var startInPrefix = slot.Start - slot.CommentStart;
        var kind = slot.IsEdition ? CompletionKind.ParameterValue : CompletionKind.ParameterName;
        return complete(prefix, prefix.Length)
            .Where(item => item.Kind == kind && item.ReplacementIndex == startInPrefix &&
                item.ReplacementLength == caret - slot.Start && item.CompletionText.All(char.IsAsciiLetter) &&
                (slot.IsEdition || (!slot.Used.Contains("-" + item.CompletionText) &&
                    (slot.RequiredFlag is null || IgnoreCase.Equals(slot.RequiredFlag, "-" + item.CompletionText)))))
            .Select(item => item with { ReplacementIndex = slot.Start, ReplacementLength = slot.End - slot.Start })
            .ToArray();
    }

    private static int? FindHeader(string source, int caret)
    {
        if (caret <= 0 || caret > source.Length)
        {
            return null;
        }

        var lineStart = caret;
        while (lineStart > 0 && source[lineStart - 1] is not ('\r' or '\n'))
        {
            lineStart--;
        }
        var comment = lineStart;
        while (comment < caret && IsSpace(source[comment]))
        {
            comment++;
        }
        var headerEnd = comment + Directive.Length;
        return headerEnd < caret && source.AsSpan(comment, Directive.Length).Equals(Directive, StringComparison.OrdinalIgnoreCase) &&
            IsSpace(source[headerEnd]) ? comment : null;
    }

    private static Slot? TryFindSlot(string source, int caret, int comment)
    {
        var headerEnd = comment + Directive.Length;
        var start = caret;
        while (start > headerEnd && char.IsAsciiLetter(source[start - 1]))
        {
            start--;
        }
        var isFlag = start > headerEnd && source[start - 1] == '-';
        var tokenStart = isFlag ? start - 1 : start;
        if (tokenStart <= headerEnd || !IsSpace(source[tokenStart - 1]))
        {
            return null;
        }

        var end = caret;
        while (end < source.Length && char.IsAsciiLetter(source[end]))
        {
            end++;
        }
        if (end < source.Length && !IsSpace(source[end]) && source[end] is not ('\r' or '\n'))
        {
            return null;
        }

        var lineEnd = end;
        while (lineEnd < source.Length && source[lineEnd] is not ('\r' or '\n'))
        {
            lineEnd++;
        }
        var leftCount = tokenStart - headerEnd;
        var preceding = Words(source, headerEnd, leftCount);
        if (!isFlag && (preceding.Length == 0 || !IgnoreCase.Equals(preceding[^1], EditionFlag)))
        {
            return null;
        }

        var used = new HashSet<string>(IgnoreCase);
        var syntaxEnd = lineEnd;
        for (var i = end + 1; i < lineEnd; i++)
        {
            if (source[i] == '#' && IsSpace(source[i - 1]))
            {
                syntaxEnd = i;
                break;
            }
        }
        var following = Words(source, end, syntaxEnd - end).AsSpan();
        var precedingOptions = isFlag ? preceding.AsSpan() : preceding.AsSpan(0, preceding.Length - 1);
        if (!ReadCompleteOptions(precedingOptions, used) || !isFlag && used.Contains(EditionFlag))
        {
            return null;
        }

        string? requiredFlag = null;
        if (isFlag && !following.IsEmpty && !following[0].StartsWith('-'))
        {
            // If another word is already bound to this flag, only repair the flag's spelling.
            requiredFlag = source[tokenStart..end];
            if (!IsCompatibleValue(requiredFlag, following[0]))
            {
                return null;
            }
            following = following[1..];
        }
        if (!ReadCompleteOptions(following, used) || !isFlag && used.Contains(EditionFlag))
        {
            return null;
        }

        // A directive-like line in a here-string, interpolation or block comment must stay inert.
        // Mask every literal directive spelling before tokenizing, so this check cannot reparse requirements.
        var masked = source.Replace(Directive, "#psamaskd", StringComparison.OrdinalIgnoreCase);
        if (PowerShellScriptParseService.ParseGuardedEditorSource(masked, out var tokens, out _) is null ||
            !tokens.Any(token => token.Kind == TokenKind.Comment && token.Extent.StartOffset == comment && token.Extent.EndOffset == lineEnd))
        {
            return null;
        }

        return new(comment, start, end, !isFlag, requiredFlag, used);
    }

    private static bool ReadCompleteOptions(ReadOnlySpan<string> words, HashSet<string> used)
    {
        for (var i = 0; i < words.Length; i++)
        {
            var flag = words[i];
            if (!used.Add(flag))
            {
                return false;
            }
            if (IgnoreCase.Equals(flag, "-RunAsAdministrator"))
            {
                continue;
            }
            if (++i == words.Length || !IsCompatibleValue(flag, words[i]))
            {
                // Module values and complex directives retain the existing explicit SDK path.
                return false;
            }
        }
        return true;
    }

    private static bool IsCompatibleValue(string flag, string value) => IgnoreCase.Equals(flag, EditionFlag)
        ? IgnoreCase.Equals(value, "Core") || IgnoreCase.Equals(value, "Desktop")
        : IgnoreCase.Equals(flag, "-Version") && value.All(ch => char.IsAsciiDigit(ch) || ch == '.') && Version.TryParse(value, out _);

    private static string[] Words(string source, int start, int length) =>
        source.Substring(start, length).Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);

    private static bool IsSpace(char value) => value is ' ' or '\t';

    private sealed record Slot(int CommentStart, int Start, int End, bool IsEdition, string? RequiredFlag, HashSet<string> Used);
}
