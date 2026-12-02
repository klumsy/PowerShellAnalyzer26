using System.Text;

namespace PowerShellAnalyzer.Application.Services;

public static class DocumentTextMerge
{
    public enum Choice { Unresolved, Editor, Disk }

    public sealed record Conflict(int FirstLine, int LineCount, string Original, string Editor, string Disk)
    {
        public string Location => LineCount switch
        {
            0 => $"Insert before original line {FirstLine}",
            1 => $"Original line {FirstLine}",
            _ => $"Original lines {FirstLine}-{FirstLine + LineCount - 1}"
        };
    }

    public sealed record Edit(int Offset, string Before, string After);
    public sealed record Composition(string Text, IReadOnlyList<Edit> Edits);

    public sealed class Plan
    {
        private readonly Part[] _parts;
        internal Plan(Part[] parts, Conflict[] conflicts, int automaticChanges)
        {
            _parts = parts;
            Conflicts = Array.AsReadOnly(conflicts);
            AutomaticChanges = automaticChanges;
        }

        public IReadOnlyList<Conflict> Conflicts { get; }
        public int AutomaticChanges { get; }

        public Composition? Compose(IReadOnlyList<Choice> choices)
        {
            if (choices.Count != Conflicts.Count || choices.Any(choice => choice is not (Choice.Editor or Choice.Disk))) return null;
            var result = new StringBuilder();
            var edits = new List<Edit>();
            var offset = 0;
            foreach (var part in _parts)
            {
                var replacement = part.ConflictIndex < 0 ? part.Result! : choices[part.ConflictIndex] == Choice.Editor
                    ? part.Editor : Conflicts[part.ConflictIndex].Disk;
                if (replacement != part.Editor) edits.Add(TrimEdit(offset, part.Editor, replacement));
                result.Append(replacement);
                offset += part.Editor.Length;
            }
            return new(result.ToString(), edits.AsReadOnly());
        }
    }

    internal sealed record Part(string Editor, string? Result, int ConflictIndex = -1);
    private readonly record struct Change(DocumentLineDiff.Change Span, bool FromEditor);

    // A conflict is a connected set of overlapping edits on the original. Insertions at the boundaries
    // of a replacement are independent; two different insertions at the same position are not.
    public static Plan? Review(string baseline, string editor, string disk, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (baseline.Length > DocumentTextComparison.CharacterLimit || editor.Length > DocumentTextComparison.CharacterLimit ||
            disk.Length > DocumentTextComparison.CharacterLimit) return null;

        var original = new DocumentLineDiff.Source(baseline);
        var mine = new DocumentLineDiff.Source(editor);
        var theirs = new DocumentLineDiff.Source(disk);
        if (DocumentLineDiff.Find(original, mine, token) is not { } editorChanges ||
            DocumentLineDiff.Find(original, theirs, token) is not { } diskChanges) return null;

        var edits = editorChanges.Select(change => new Change(change, true))
            .Concat(diskChanges.Select(change => new Change(change, false)))
            .OrderBy(change => change.Span.Start).ThenBy(change => change.Span.End).ToArray();
        var parts = new List<Part>();
        var conflicts = new List<Conflict>();
        var automatic = 0;
        var previous = 0;
        for (var i = 0; i < edits.Length;)
        {
            token.ThrowIfCancellationRequested();
            var start = edits[i].Span.Start;
            var end = edits[i].Span.End;
            var fragment = LeavesFinalFragment(edits[i]);
            var j = i + 1;
            while (j < edits.Length && (edits[j].Span.Start < end ||
                end == start && edits[j].Span.Start == start && edits[j].Span.End == start ||
                fragment && end == original.Lines.Count && edits[j].Span.Start == end))
            {
                end = Math.Max(end, edits[j].Span.End);
                fragment |= LeavesFinalFragment(edits[j]);
                j++;
            }
            AddUnchanged(previous, start);
            var left = Render(mine, true, start, end, i, j);
            var right = Render(theirs, false, start, end, i, j);
            var basis = original.Slice(start, end);
            if (left == right || right == basis || left == basis)
            {
                parts.Add(new(left, left == basis ? right : left));
                automatic++;
            }
            else
            {
                parts.Add(new(left, null, conflicts.Count));
                conflicts.Add(new(start + 1, end - start, basis, left, right));
            }
            previous = end;
            i = j;
        }
        AddUnchanged(previous, original.Lines.Count);
        return new(parts.ToArray(), conflicts.ToArray(), automatic);

        // Appending at EOF must not silently concatenate onto a line whose terminator the other side removed.
        bool LeavesFinalFragment(Change change) => change.Span.ReplacementEnd > change.Span.ReplacementStart &&
            (change.FromEditor ? mine : theirs).Lines[change.Span.ReplacementEnd - 1].Ending == "EOF";

        void AddUnchanged(int from, int to)
        {
            if (to <= from) return;
            var text = original.Slice(from, to);
            parts.Add(new(text, text));
        }

        string Render(DocumentLineDiff.Source source, bool fromEditor, int from, int to, int first, int last)
        {
            var result = new StringBuilder();
            for (var index = first; index < last; index++)
            {
                var edit = edits[index];
                if (edit.FromEditor != fromEditor) continue;
                result.Append(original.Slice(from, edit.Span.Start));
                result.Append(source.Slice(edit.Span.ReplacementStart, edit.Span.ReplacementEnd));
                from = edit.Span.End;
            }
            return result.Append(original.Slice(from, to)).ToString();
        }
    }

    private static Edit TrimEdit(int offset, string before, string after)
    {
        var start = 0;
        while (start < before.Length && start < after.Length && before[start] == after[start]) start++;
        var left = before.Length;
        var right = after.Length;
        while (left > start && right > start && before[left - 1] == after[right - 1])
        {
            left--;
            right--;
        }
        return new(offset + start, before[start..left], after[start..right]);
    }
}
