using AvaloniaEdit.Document;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Application.Services;

namespace PowerShellAnalyzer.App.Views;

public partial class DocumentEditorView
{
    internal bool ApplyDiskMerge(DocumentTabViewModel target, string editorText, DocumentDiskBaseline baseline,
        WorkspaceDocumentText disk, DocumentTextMerge.Composition composition)
    {
        if (!ReferenceEquals(DataContext, target) || !ReferenceEquals(target.DiskBaseline, baseline) ||
            Editor.IsReadOnly || Editor.Text != editorText || target.Text != editorText) return false;

        var accepted = new DocumentDiskBaseline(disk.Text, disk.Encoding);
        using (Editor.Document.RunUpdate())
        {
            // This metadata belongs to the same Undo as the text. A later save creates a different
            // baseline identity, so Undo cannot bring back a stale save precondition after that save.
            Editor.Document.UndoStack.Push(new BaselineUndo(target, baseline, accepted));
            foreach (var edit in composition.Edits.Reverse())
                Editor.Document.Replace(edit.Offset, edit.Before.Length, edit.After);
            target.TryReplaceDiskBaseline(baseline, accepted);
        }
        return true;
    }

    private sealed class BaselineUndo(DocumentTabViewModel target, DocumentDiskBaseline before, DocumentDiskBaseline after) : IUndoableOperation
    {
        public void Undo() => target.TryReplaceDiskBaseline(after, before);
        public void Redo() => target.TryReplaceDiskBaseline(before, after);
    }
}
