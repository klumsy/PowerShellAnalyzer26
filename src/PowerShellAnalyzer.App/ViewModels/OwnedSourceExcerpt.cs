using System.Text;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed class OwnedSourceExcerpt
{
    internal const int MaxLineLength = 220;
    internal const int FullSourceLineLimit = 3000;
    internal const int FullSourceLineLengthLimit = 8192;

    private OwnedSourceExcerpt(string text, int firstLine, int markedLine, bool isExecution, bool hasClippedLines,
        int? markedColumn, int? excerptColumn)
    {
        Text = text;
        FirstLine = firstLine;
        MarkedLine = markedLine;
        IsExecution = isExecution;
        HasClippedLines = hasClippedLines;
        MarkedColumn = markedColumn;
        ExcerptColumn = excerptColumn;
    }

    public string Text { get; }
    public int FirstLine { get; }
    public int MarkedLine { get; }
    public bool IsExecution { get; }
    public bool HasClippedLines { get; }
    public bool IsFullSource { get; private init; }
    public int? MarkedColumn { get; }
    internal int? ExcerptColumn { get; }
    internal bool IsHistorical { get; private init; }
    internal bool IsError { get; private init; }

    internal OwnedSourceExcerpt AsHistorical() =>
        new(Text, FirstLine, MarkedLine, false, HasClippedLines, MarkedColumn, ExcerptColumn) { IsHistorical = true };

    internal static OwnedSourceExcerpt FromRuntimeError(RuntimeErrorSource source) =>
        new(source.CapturedLine, source.Line, source.Line, false, source.IsClipped, source.Column,
            source.Column - source.FirstColumn + 1) { IsHistorical = true, IsError = true };

    internal static OwnedSourceExcerpt? FromFullCapture(string source, int markedLine, bool isExecution, int markedColumn,
        CancellationToken token)
    {
        if (source.Length is 0 or > OwnedDebuggerSourceCapture.CharacterLimit || markedLine < 1)
        {
            return null;
        }

        var rest = source.AsSpan();
        int? column = null;
        for (var line = 1; ; ++line)
        {
            token.ThrowIfCancellationRequested();
            var end = rest.IndexOfAny('\r', '\n');
            var content = end < 0 ? rest : rest[..end];
            if (line > FullSourceLineLimit || content.Length > FullSourceLineLengthLimit)
            {
                return null;
            }
            if (line == markedLine && markedColumn > 0 && markedColumn - 1 <= content.Length &&
                !SplitsSurrogatePair(content, markedColumn - 1))
            {
                column = markedColumn;
            }
            if (end < 0)
            {
                return markedLine <= line ? new(source, 1, markedLine, isExecution, false, column, column) { IsFullSource = true } : null;
            }
            rest = rest[(end + (rest[end..].StartsWith("\r\n", StringComparison.Ordinal) ? 2 : 1))..];
        }
    }

    internal static OwnedSourceExcerpt? FromCapture(string? source, int targetLine, bool isExecution, int targetColumn = 0)
    {
        if (string.IsNullOrEmpty(source) || targetLine < 1)
        {
            return null;
        }

        var firstLine = Math.Max(1, targetLine - 2);
        var excerpt = new StringBuilder();
        var remaining = source.AsSpan();
        ReadOnlySpan<char> separator = default;
        var foundTarget = false;
        var clipped = false;
        int? markedColumn = null;
        int? excerptColumn = null;
        for (var line = 1L; line <= (long)targetLine + 2 && !remaining.IsEmpty; line++)
        {
            var end = remaining.IndexOfAny('\r', '\n');
            var content = end < 0 ? remaining : remaining[..end];
            if (line >= firstLine)
            {
                if (line > firstLine)
                {
                    excerpt.Append(separator);
                }
                var marked = line == targetLine;
                var targetOffset = targetColumn - 1;
                var hasColumn = marked && targetColumn > 0 && targetOffset <= content.Length &&
                    !SplitsSurrogatePair(content, targetOffset);
                var start = 0;
                var endOffset = content.Length;
                if (endOffset > MaxLineLength)
                {
                    // Keep the actual statement and some context while leaving all copied characters unchanged.
                    if (hasColumn && targetOffset >= MaxLineLength - 24)
                    {
                        start = targetOffset - MaxLineLength / 3;
                        if (SplitsSurrogatePair(content, start)) start++;
                    }
                    endOffset = start + Math.Min(MaxLineLength, content.Length - start);
                    if (SplitsSurrogatePair(content, endOffset)) endOffset--;
                    clipped = true;
                }
                excerpt.Append(content[start..endOffset]);
                if (hasColumn)
                {
                    markedColumn = targetColumn;
                    excerptColumn = targetColumn - start;
                }
                foundTarget |= marked;
            }

            if (end < 0)
            {
                break;
            }
            var delimiterLength = remaining[end..].StartsWith("\r\n", StringComparison.Ordinal) ? 2 : 1;
            separator = remaining.Slice(end, delimiterLength);
            remaining = remaining[(end + delimiterLength)..];
        }

        return foundTarget ? new(excerpt.ToString(), firstLine, targetLine, isExecution, clipped, markedColumn, excerptColumn) : null;
    }

    private static bool SplitsSurrogatePair(ReadOnlySpan<char> text, int offset) =>
        offset > 0 && offset < text.Length && char.IsHighSurrogate(text[offset - 1]) && char.IsLowSurrogate(text[offset]);
}
