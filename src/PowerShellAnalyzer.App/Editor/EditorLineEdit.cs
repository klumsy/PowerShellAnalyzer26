using AvaloniaEdit.Document;

namespace PowerShellAnalyzer.App.Editor;

public enum EditorLineAction { MoveUp, MoveDown, DuplicateUp, DuplicateDown, Delete }

internal sealed record EditorLineEdit(int Offset, string Before, string After, int Anchor, int Caret,
    EditorLineAction Action, int FirstLine, int LastLine)
{
    internal static EditorLineEdit? Plan(TextDocument document, int anchor, int caret, EditorLineAction action)
    {
        var start = Math.Min(anchor, caret);
        var end = Math.Max(anchor, caret);
        var first = document.GetLineByOffset(start);
        // A selection through column one ends before that line, even when it is backward.
        var last = document.GetLineByOffset(end > start ? end - 1 : end);
        var content = document.GetText(first.Offset, last.EndOffset - first.Offset);
        var count = last.LineNumber - first.LineNumber + 1;
        var tail = Delimiter(last);
        var offset = first.Offset;
        var destination = offset;
        var destinationTail = tail.Length;
        var removedLength = content.Length;
        var lineDelta = 0;
        string replacement;

        switch (action)
        {
            case EditorLineAction.MoveUp when first.PreviousLine is { } above && !IsTerminalEmpty(last):
                offset = destination = above.Offset;
                var leftSeparator = Delimiter(above);
                replacement = content + leftSeparator + document.GetText(above);
                removedLength = last.EndOffset - offset;
                destinationTail = leftSeparator.Length;
                break;
            case EditorLineAction.MoveDown when last.NextLine is { } below && !IsTerminalEmpty(below):
                replacement = document.GetText(below) + tail + content;
                removedLength = below.EndOffset - offset;
                destination += below.Length + tail.Length;
                destinationTail = below.DelimiterLength;
                break;
            case EditorLineAction.DuplicateUp:
                var following = PreferredDelimiter();
                replacement = content + following;
                removedLength = 0;
                destinationTail = following.Length;
                lineDelta = count;
                break;
            case EditorLineAction.DuplicateDown:
                var preceding = PreferredDelimiter();
                offset = last.EndOffset;
                destination = offset + preceding.Length;
                replacement = preceding + content;
                removedLength = 0;
                lineDelta = count;
                break;
            case EditorLineAction.Delete:
                if (last.DelimiterLength == 0 && first.PreviousLine is { } previous)
                {
                    offset = previous.EndOffset;
                    destination = previous.Offset;
                }
                removedLength = last.Offset + last.TotalLength - offset;
                lineDelta = -Math.Min(count, document.LineCount - 1);
                replacement = string.Empty;
                break;
            default:
                return null;
        }

        var before = document.GetText(offset, removedLength);
        if (before == replacement) return null;
        // A lone CR next to a lone LF would silently turn two lines into one. Refuse a
        // rotation or copy with that boundary rather than normalizing the source.
        var left = offset > 0 ? document.GetCharAt(offset - 1) : '\0';
        var right = offset + removedLength < document.TextLength ? document.GetCharAt(offset + removedLength) : '\0';
        if (CountBreaks(replacement, left, right) - CountBreaks(before, left, right) != lineDelta) return null;

        return new(offset, before, replacement, Map(anchor), Map(caret), action, first.LineNumber, last.LineNumber);

        int Map(int old) => action == EditorLineAction.Delete ? destination :
            destination + Math.Min(old - first.Offset, content.Length + destinationTail);
        string Delimiter(DocumentLine line) => document.GetText(line.EndOffset, line.DelimiterLength);
        string PreferredDelimiter() => tail.Length > 0 ? tail :
            last.PreviousLine is { } prior ? Delimiter(prior) : "\n";
        static bool IsTerminalEmpty(DocumentLine line) => line.NextLine is null && line.Length == 0;
    }

    private static int CountBreaks(string slice, char left, char right)
    {
        var count = left is '\r' or '\n' ? 1 : 0;
        foreach (var ch in slice)
        {
            if (ch == '\r' || ch == '\n' && left != '\r') count++;
            left = ch;
        }
        if (right == '\r' || right == '\n' && left != '\r') count++;
        return count;
    }
}
