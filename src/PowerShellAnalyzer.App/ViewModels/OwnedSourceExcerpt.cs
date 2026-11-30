using System.Text;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed class OwnedSourceExcerpt
{
    internal const int MaxLineLength = 220;

    private OwnedSourceExcerpt(string text, int firstLine, int markedLine, bool isExecution, bool hasClippedLines)
    {
        Text = text;
        FirstLine = firstLine;
        MarkedLine = markedLine;
        IsExecution = isExecution;
        HasClippedLines = hasClippedLines;
    }

    public string Text { get; }
    public int FirstLine { get; }
    public int MarkedLine { get; }
    public bool IsExecution { get; }
    public bool HasClippedLines { get; }

    internal static OwnedSourceExcerpt? FromCapture(string? source, int targetLine, bool isExecution)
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
                if (content.Length > MaxLineLength)
                {
                    // Leave captured text unchanged, without splitting a surrogate pair or inserting an ellipsis.
                    var length = char.IsHighSurrogate(content[MaxLineLength - 1]) ? MaxLineLength - 1 : MaxLineLength;
                    content = content[..length];
                    clipped = true;
                }
                excerpt.Append(content);
                foundTarget |= line == targetLine;
            }

            if (end < 0)
            {
                break;
            }
            var delimiterLength = remaining[end..].StartsWith("\r\n", StringComparison.Ordinal) ? 2 : 1;
            separator = remaining.Slice(end, delimiterLength);
            remaining = remaining[(end + delimiterLength)..];
        }

        return foundTarget ? new(excerpt.ToString(), firstLine, targetLine, isExecution, clipped) : null;
    }
}
