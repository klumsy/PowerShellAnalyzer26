namespace PowerShellAnalyzer.App.ViewModels;

internal static class SourceBookmarkLines
{
    internal static IEnumerable<SourceLine> Read(string text)
    {
        var start = 0;
        var number = 1;
        while (start <= text.Length)
        {
            var length = text.AsSpan(start).IndexOfAny('\r', '\n');
            if (length < 0)
            {
                yield return new(number, start, text.Length, text.Length);
                yield break;
            }
            var end = start + length;
            var next = end + (text[end] == '\r' && end + 1 < text.Length && text[end + 1] == '\n' ? 2 : 1);
            yield return new(number++, start, end, next);
            start = next;
        }
    }

    internal static int[] Remap(IReadOnlyCollection<int> bookmarks, string before, string after, SourceTextEdit edit)
    {
        if (bookmarks.Count == 0) return [];
        var remaining = bookmarks.ToHashSet();
        var offsets = new List<int>(remaining.Count);
        foreach (var line in Read(before))
        {
            if (!remaining.Remove(line.Number)) continue;
            if (MapOffset(line, before.Length, edit) is { } offset)
                offsets.Add(Math.Clamp(offset, 0, after.Length));
            if (remaining.Count == 0) break;
        }

        offsets.Sort();
        var index = 0;
        var mapped = new List<int>(offsets.Count);
        foreach (var line in Read(after))
        {
            if (index >= offsets.Count) break;
            if (offsets[index] >= line.Next && line.End != after.Length) continue;
            mapped.Add(line.Number);
            while (index < offsets.Count && (offsets[index] < line.Next || line.End == after.Length)) index++;
        }
        return mapped.ToArray();
    }

    private static int? MapOffset(SourceLine line, int oldLength, SourceTextEdit edit)
    {
        if (edit.OldEnd <= line.Start)
        {
            // Keep the text to the right of an insertion. A final empty line disappears
            // if its preceding delimiter is removed without a replacement line.
            if (line.Start == oldLength && edit.Removed.Length > 0 && edit.OldEnd == oldLength &&
                edit.Inserted.AsSpan().IndexOfAny('\r', '\n') < 0)
                return null;
            return line.Start + edit.Delta;
        }
        if (edit.Offset > line.Start) return line.Start;

        // Do not move a wholly deleted line's mark onto unrelated following text.
        if (edit.OldEnd >= line.Next && (line.Next > line.End || edit.Inserted.Length == 0))
            return null;
        return edit.OldEnd < line.End ? edit.Offset + edit.Inserted.Length : edit.Offset;
    }

    internal readonly record struct SourceLine(int Number, int Start, int End, int Next);
}
