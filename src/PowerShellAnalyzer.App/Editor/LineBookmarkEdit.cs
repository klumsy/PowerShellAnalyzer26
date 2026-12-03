using AvaloniaEdit.Document;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Editor;

internal sealed class LineBookmarkEdit(DocumentTabViewModel document, EditorLineEdit plan) : IUndoableOperation
{
    private int[] _removed = [];
    private int Count => plan.LastLine - plan.FirstLine + 1;

    public void Undo() => document.PendingLineBookmarkEdit = (this, true);
    public void Redo() => document.PendingLineBookmarkEdit = (this, false);

    internal bool Matches(SourceTextEdit edit, bool undo) => edit.Offset == plan.Offset &&
        edit.Removed == (undo ? plan.After : plan.Before) && edit.Inserted == (undo ? plan.Before : plan.After);

    internal IEnumerable<int> Apply(IReadOnlyCollection<int> lines, bool undo)
    {
        var first = plan.FirstLine;
        var last = plan.LastLine;
        return plan.Action switch
        {
            EditorLineAction.MoveUp => undo ? Move(lines, first - 1, last - 1, 1) : Move(lines, first, last, -1),
            EditorLineAction.MoveDown => undo ? Move(lines, first + 1, last + 1, -1) : Move(lines, first, last, 1),
            EditorLineAction.DuplicateUp => Duplicate(lines, first, undo),
            EditorLineAction.DuplicateDown => Duplicate(lines, last + 1, undo),
            _ => Delete(lines, undo)
        };
    }

    private IEnumerable<int> Move(IReadOnlyCollection<int> lines, int first, int last, int delta) =>
        lines.Select(line => line >= first && line <= last ? line + delta :
            delta == -1 && line == first - 1 ? line + Count :
            delta == 1 && line == last + 1 ? line - Count : line);

    private IEnumerable<int> Duplicate(IReadOnlyCollection<int> lines, int insertAt, bool undo) => undo
        ? lines.Where(line => line < insertAt || line >= insertAt + Count)
            .Select(line => line < insertAt ? line : line - Count)
        : lines.Select(line => line < insertAt ? line : line + Count);

    private IEnumerable<int> Delete(IReadOnlyCollection<int> lines, bool undo)
    {
        if (undo)
            return lines.Select(line => line < plan.FirstLine ? line : line + Count).Concat(_removed);
        _removed = lines.Where(line => line >= plan.FirstLine && line <= plan.LastLine).ToArray();
        return lines.Where(line => line < plan.FirstLine || line > plan.LastLine)
            .Select(line => line < plan.FirstLine ? line : line - Count);
    }
}
