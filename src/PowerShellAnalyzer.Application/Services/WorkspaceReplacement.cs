using System.Text;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Application.Services;

public static class WorkspaceReplacement
{
    public const int MaximumReplacementLength = 1024;

    public sealed record Edit(int Offset, string Before, string After);
    public sealed record PreviewLine(int Line, string Before, string After);
    public sealed record Change(string Original, string Updated, IReadOnlyList<Edit> Edits, IReadOnlyList<PreviewLine> Lines);

    public static bool IsValidReplacement(string replacement) => replacement.Length <= MaximumReplacementLength &&
        replacement.AsSpan().IndexOfAny('\r', '\n', '\0') < 0;

    public static Change? ComposeRename(WorkspaceSource source, IReadOnlyList<WorkspaceReference> occurrences,
        string oldName, string newName, CancellationToken token = default)
    {
        if (source is { Path: null, Buffer: null } || source.Text.Length > WorkspaceTextMatch.MaxSourceCharacters) return null;
        var path = source.Path ?? source.DisplayPath;
        var fingerprint = WorkspaceTextMatch.Fingerprint(source.Text);
        var matches = new List<WorkspaceTextMatch>();
        foreach (var occurrence in occurrences)
        {
            token.ThrowIfCancellationRequested();
            var start = occurrence.Offset - occurrence.Column + 1;
            var before = occurrence.RenameSpelling?.Before ?? oldName;
            var after = occurrence.RenameSpelling?.After ?? newName;
            if (!ReferenceEquals(occurrence.Source, source) || start < 0 || occurrence.Offset < start ||
                occurrence.Length == 0 || occurrence.Length != before.Length || occurrence.Offset > source.Text.Length - occurrence.Length ||
                !source.Text.AsSpan(occurrence.Offset, occurrence.Length).Equals(before, StringComparison.OrdinalIgnoreCase))
                return null;
            var tail = source.Text.AsSpan(start);
            var newline = tail.IndexOfAny('\r', '\n');
            var line = (newline >= 0 ? tail[..newline] : tail).ToString();
            var spelling = source.Text.Substring(occurrence.Offset, occurrence.Length);
            var match = new WorkspaceTextMatch(path, source.DisplayPath, occurrence.Line, occurrence.Column, line,
                "", spelling, "", source.Buffer is not null) { SourceFingerprint = fingerprint, ExpandedReplacement = after };
            if (match.LocateIn(source.Text) != occurrence.Offset) return null;
            matches.Add(match);
        }
        return ComposeExpanded(source.Text, matches, newName, token, useExpandedReplacement: true, allowEmptyMatch: false);
    }

    public static Change? Compose(string source, IReadOnlyList<WorkspaceTextMatch> matches, string replacement,
        CancellationToken token = default, bool useRegex = false) =>
        ComposeExpanded(source, matches, replacement, token, useRegex, useRegex);

    private static Change? ComposeExpanded(string source, IReadOnlyList<WorkspaceTextMatch> matches, string replacement,
        CancellationToken token, bool useExpandedReplacement, bool allowEmptyMatch)
    {
        if (source.Length > WorkspaceTextMatch.MaxSourceCharacters || !IsValidReplacement(replacement)) return null;
        var fingerprint = WorkspaceTextMatch.Fingerprint(source);
        var edits = new List<Edit>();
        var preview = new List<PreviewLine>();
        var output = new StringBuilder(source.Length);
        var lineNumber = 1;
        var lineStart = 0;
        var copied = 0;
        foreach (var line in matches.GroupBy(match => match.Line).OrderBy(group => group.Key))
        {
            token.ThrowIfCancellationRequested();
            if (line.Key < 1) return null;
            while (lineNumber < line.Key)
            {
                var newline = source.AsSpan(lineStart).IndexOfAny('\r', '\n');
                if (newline < 0) return null;
                var end = lineStart + newline;
                lineStart = end + (source[end] == '\r' && end + 1 < source.Length && source[end + 1] == '\n' ? 2 : 1);
                lineNumber++;
            }

            var newlineOffset = source.AsSpan(lineStart).IndexOfAny('\r', '\n');
            var lineLength = newlineOffset < 0 ? source.Length - lineStart : newlineOffset;
            var originalLine = source.Substring(lineStart, lineLength);
            var newLine = new StringBuilder(lineLength);
            var copiedInLine = 0;
            var previousStart = -1;
            int? firstChange = null;
            foreach (var match in line.OrderBy(match => match.Column))
            {
                var start = match.Column - 1;
                var length = match.MatchedText.Length;
                var value = useExpandedReplacement ? match.ExpandedReplacement : replacement;
                if (match.SourceFingerprint != fingerprint || match.SourceLine != originalLine || start < copiedInLine ||
                    start == previousStart || (!allowEmptyMatch && length == 0) || value is null || !IsValidReplacement(value) ||
                    start > originalLine.Length - length || !originalLine.AsSpan(start, length).SequenceEqual(match.MatchedText))
                    return null;

                previousStart = start;
                var offset = lineStart + start;
                if (value != match.MatchedText)
                {
                    firstChange ??= start;
                    edits.Add(new(offset, match.MatchedText, value));
                    output.Append(source, copied, offset - copied).Append(value);
                    copied = offset + length;
                }
                newLine.Append(originalLine, copiedInLine, start - copiedInLine).Append(value);
                copiedInLine = start + length;
            }

            if (firstChange is { } first)
            {
                newLine.Append(originalLine, copiedInLine, originalLine.Length - copiedInLine);
                preview.Add(new(lineNumber, ClipLine(originalLine, first), ClipLine(newLine.ToString(), first)));
            }
        }

        output.Append(source, copied, source.Length - copied);
        return new(source, output.ToString(), edits, preview);
    }

    private static string ClipLine(string text, int firstChange)
    {
        const int limit = 480;
        if (text.Length <= limit) return text;
        var start = Math.Min(Math.Max(0, firstChange - 70), text.Length - limit);
        if (start > 0 && char.IsLowSurrogate(text[start])) start--;
        var end = Math.Min(text.Length, start + limit);
        if (end < text.Length && char.IsLowSurrogate(text[end])) end--;
        return (start > 0 ? "..." : "") + text[start..end] + (end < text.Length ? "..." : "");
    }
}
