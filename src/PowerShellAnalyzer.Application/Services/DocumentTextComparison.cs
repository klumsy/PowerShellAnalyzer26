namespace PowerShellAnalyzer.Application.Services;

public static class DocumentTextComparison
{
    public const int CharacterLimit = 500_000;
    private const int MatrixLimit = 1_000_000;
    private const int ContextLines = 2;
    private const int VisibleRowLimit = 2_000;

    public sealed record Line(int? DiskNumber, int? EditorNumber, string Text, string Ending, string Marker)
    {
        public bool IsAdded => Marker == "+";
        public bool IsRemoved => Marker == "-";
        public bool IsGap => DiskNumber is null && EditorNumber is null;
        public bool IsChange => IsAdded || IsRemoved;
        public string Preview => Text.Length <= 360 ? Text : Text[..(char.IsHighSurrogate(Text[359]) ? 359 : 360)] + "...";
    }

    public sealed record Result(IReadOnlyList<Line> Lines, int Added, int Removed, bool HasClippedRows);

    // Null means the inputs cannot be compared within the work budget, not that they are identical.
    public static Result? Compare(string disk, string editor, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (disk.Length > CharacterLimit || editor.Length > CharacterLimit)
        {
            return null;
        }
        if (disk == editor)
        {
            return new([], 0, 0, false);
        }

        var before = ReadLines(disk);
        var after = ReadLines(editor);
        var start = 0;
        while (start < Math.Min(before.Count, after.Count) && before[start] == after[start])
        {
            start++;
        }
        var beforeEnd = before.Count;
        var afterEnd = after.Count;
        while (beforeEnd > start && afterEnd > start && before[beforeEnd - 1] == after[afterEnd - 1])
        {
            beforeEnd--;
            afterEnd--;
        }

        var removals = beforeEnd - start;
        var additions = afterEnd - start;
        var stride = additions + 1;
        if ((long)(removals + 1) * stride > MatrixLimit)
        {
            return null;
        }

        // Only the unequal middle needs the longest-common-subsequence table.
        var lengths = new int[(removals + 1) * stride];
        for (var i = removals - 1; i >= 0; i--)
        {
            cancellationToken.ThrowIfCancellationRequested();
            for (var j = additions - 1; j >= 0; j--)
            {
                var index = i * stride + j;
                lengths[index] = before[start + i] == after[start + j]
                    ? lengths[index + stride + 1] + 1
                    : Math.Max(lengths[index + stride], lengths[index + 1]);
            }
        }

        var rows = new List<Line>();
        var skipped = Math.Max(0, start - ContextLines);
        var added = 0;
        var removed = 0;
        var clipped = false;
        var equalCount = 0;
        var equalStart = 0;
        for (var k = skipped; k < start; k++)
        {
            EmitEqual(k, k);
        }
        int left = 0, right = 0;
        while (left < removals || right < additions)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (left < removals && right < additions && before[start + left] == after[start + right])
            {
                if (equalCount == 0)
                {
                    equalStart = left;
                }
                equalCount++;
                left++;
                right++;
                continue;
            }

            FlushEqualRun();
            var index = left * stride + right;
            if (left < removals && (right == additions || lengths[index + stride] >= lengths[index + 1]))
            {
                var number = start + left++;
                var line = before[number];
                removed++;
                Emit(new(number + 1, null, line.Text, line.Ending, "-"));
            }
            else
            {
                var number = start + right++;
                var line = after[number];
                added++;
                Emit(new(null, number + 1, line.Text, line.Ending, "+"));
            }
        }
        FlushEqualRun();
        var following = Math.Min(ContextLines, before.Count - beforeEnd);
        for (var k = 0; k < following; k++)
        {
            EmitEqual(beforeEnd + k, afterEnd + k);
        }
        return new(rows, added, removed, clipped);

        void FlushEqualRun()
        {
            var editorStart = right - equalCount;
            for (var k = 0; k < equalCount;)
            {
                if (k == ContextLines && equalCount > ContextLines * 2)
                {
                    var hidden = equalCount - ContextLines * 2;
                    Emit(new(null, null, $"{hidden} unchanged line{(hidden == 1 ? "" : "s")}", "", ""));
                    k += hidden;
                }
                EmitEqual(start + equalStart + k, start + editorStart + k);
                k++;
            }
            equalCount = 0;
        }

        void EmitEqual(int diskIndex, int editorIndex) =>
            Emit(new(diskIndex + 1, editorIndex + 1, before[diskIndex].Text, "", ""));

        void Emit(Line line)
        {
            if (rows.Count < VisibleRowLimit)
            {
                rows.Add(line);
            }
            else
            {
                clipped = true;
            }
        }
    }

    private static List<(string Text, string Ending)> ReadLines(string text)
    {
        var lines = new List<(string, string)>();
        for (var offset = 0; offset < text.Length;)
        {
            var length = text.AsSpan(offset).IndexOfAny('\r', '\n');
            if (length < 0)
            {
                lines.Add((text[offset..], "EOF"));
                break;
            }
            var end = offset + length;
            var crlf = text[end] == '\r' && end + 1 < text.Length && text[end + 1] == '\n';
            lines.Add((text.Substring(offset, length), crlf ? "CRLF" : text[end] == '\r' ? "CR" : "LF"));
            offset = end + (crlf ? 2 : 1);
        }
        return lines;
    }
}
