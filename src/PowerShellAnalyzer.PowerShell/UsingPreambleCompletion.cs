using System.Management.Automation.Language;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.PowerShell;

internal static class UsingPreambleCompletion
{
    private const string NamespaceKeyword = "namespace";
    private const string NamespaceProbe = "using namespace PsaCompletionProbe";

    public static bool? CheckSpaceTrigger(string source, int caret)
    {
        if (caret <= 1 || caret > source.Length || source[caret - 1] != ' ' || FindSlot(source, caret) is not { } slot)
        {
            return null;
        }

        // A recognized slot that fails proof must not trigger the general editor pre-parse.
        return !IsSpace(source[caret - 2]) && slot.Start == caret && slot.End == caret && HasPreambleOwner(source, slot);
    }

    public static CompletionItem[]? Complete(string source, int caret, Func<string, int, CompletionItem[]> complete)
    {
        if (FindSlot(source, caret) is not { } slot || !HasPreambleOwner(source, slot))
        {
            return null;
        }

        // Query only the active prefix: the following script body can hide native using-kind rows.
        // A wildcard asks the SDK for root namespaces; it is never inserted into the document.
        var prefix = source[slot.UsingStart..caret];
        var query = slot.IsNamespace ? prefix + "*" : prefix;
        var kind = slot.IsNamespace ? CompletionKind.Namespace : CompletionKind.Keyword;
        var length = slot.IsNamespace ? 1 : caret - slot.Start;
        return complete(query, query.Length)
            .Where(item => item.Kind == kind && item.ReplacementIndex == slot.Start - slot.UsingStart &&
                item.ReplacementLength == length)
            .Select(item => item with { ReplacementIndex = slot.Start, ReplacementLength = slot.End - slot.Start })
            .ToArray();
    }

    private static Slot? FindSlot(string source, int caret)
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
        var start = SkipSpaces(source, lineStart, caret);
        var keywordEnd = start + "using".Length;
        if (keywordEnd >= caret || !source.AsSpan(start, "using".Length).Equals("using", StringComparison.OrdinalIgnoreCase) ||
            !IsSpace(source[keywordEnd]))
        {
            return null;
        }

        var lineEnd = caret;
        while (lineEnd < source.Length && source[lineEnd] is not ('\r' or '\n'))
        {
            lineEnd++;
        }
        var wordStart = SkipSpaces(source, keywordEnd, caret);
        var wordEnd = wordStart;
        while (wordEnd < lineEnd && char.IsAsciiLetter(source[wordEnd]))
        {
            wordEnd++;
        }

        if (caret <= wordEnd && IsTrailingTrivia(source, wordEnd, lineEnd))
        {
            return new(start, wordStart, wordEnd, lineEnd, false);
        }

        // A typed namespace prefix (including a quoted value) already works through the normal SDK route.
        if (wordEnd < caret && IsSpace(source[wordEnd]) &&
            source.AsSpan(wordStart, wordEnd - wordStart).Equals(NamespaceKeyword, StringComparison.OrdinalIgnoreCase) &&
            SkipSpaces(source, wordEnd, caret) == caret && IsTrailingTrivia(source, caret, lineEnd))
        {
            return new(start, caret, caret, lineEnd, true);
        }
        return null;
    }

    private static bool HasPreambleOwner(string source, Slot slot)
    {
        // Establish that this is a root using statement, not text in a string, function or later command.
        // Mask requirement spellings before the proof parse so their contents are not reparsed.
        var probe = string.Concat(source.AsSpan(0, slot.UsingStart), NamespaceProbe, source.AsSpan(slot.LineEnd))
            .Replace("#requires", "#psamaskd", StringComparison.OrdinalIgnoreCase);
        return PowerShellScriptParseService.ParseGuardedEditorSource(probe, out _, out var errors) is { } script &&
            !errors.Any(error => error.ErrorId == "UsingMustBeAtStartOfScript" && error.Extent.StartOffset == slot.UsingStart) &&
            script.UsingStatements.Any(statement => statement.UsingStatementKind == UsingStatementKind.Namespace &&
                statement.Extent.StartOffset == slot.UsingStart && statement.Extent.EndOffset == slot.UsingStart + NamespaceProbe.Length);
    }

    private static bool IsTrailingTrivia(string source, int from, int lineEnd)
    {
        var next = SkipSpaces(source, from, lineEnd);
        return next == lineEnd || next > from && source[next] == '#';
    }

    private static int SkipSpaces(string source, int offset, int end)
    {
        while (offset < end && IsSpace(source[offset]))
        {
            offset++;
        }
        return offset;
    }

    private static bool IsSpace(char character) => character is ' ' or '\t';

    private readonly record struct Slot(int UsingStart, int Start, int End, int LineEnd, bool IsNamespace);
}
