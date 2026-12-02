namespace PowerShellAnalyzer.Application.Services;

public static class DocumentTextComparison
{
    public const int CharacterLimit = 500_000;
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

    public static Result? Compare(string disk, string editor, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (disk.Length > CharacterLimit || editor.Length > CharacterLimit) return null;
        if (disk == editor) return new([], 0, 0, false);

        var before = new DocumentLineDiff.Source(disk);
        var after = new DocumentLineDiff.Source(editor);
        if (DocumentLineDiff.Find(before, after, cancellationToken) is not { Count: > 0 } changes) return null;

        var rows = new List<Line>();
        var clipped = false;
        var first = Math.Max(0, changes[0].Start - ContextLines);
        EmitUnchanged(first, first, changes[0].Start - first);
        var added = 0;
        var removed = 0;
        for (var i = 0; i < changes.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var change = changes[i];
            for (var index = change.Start; index < change.End; index++)
            {
                var line = before.Lines[index];
                Emit(new(index + 1, null, line.Text, line.Ending, "-"));
            }
            for (var index = change.ReplacementStart; index < change.ReplacementEnd; index++)
            {
                var line = after.Lines[index];
                Emit(new(null, index + 1, line.Text, line.Ending, "+"));
            }
            removed += change.End - change.Start;
            added += change.ReplacementEnd - change.ReplacementStart;
            var count = i + 1 < changes.Count ? changes[i + 1].Start - change.End :
                Math.Min(ContextLines, before.Lines.Count - change.End);
            EmitUnchanged(change.End, change.ReplacementEnd, count);
        }
        return new(rows, added, removed, clipped);

        void EmitUnchanged(int left, int right, int count)
        {
            for (var offset = 0; offset < count; offset++)
            {
                if (offset == ContextLines && count > ContextLines * 2)
                {
                    var hidden = count - ContextLines * 2;
                    Emit(new(null, null, $"{hidden} unchanged line{(hidden == 1 ? "" : "s")}", "", ""));
                    offset += hidden;
                }
                Emit(new(left + offset + 1, right + offset + 1, before.Lines[left + offset].Text, "", ""));
            }
        }

        void Emit(Line line)
        {
            if (rows.Count < VisibleRowLimit) rows.Add(line);
            else clipped = true;
        }
    }
}
