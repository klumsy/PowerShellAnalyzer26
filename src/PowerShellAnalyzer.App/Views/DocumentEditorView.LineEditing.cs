using Avalonia.Input;
using AvaloniaEdit.Editing;
using PowerShellAnalyzer.App.Editor;

namespace PowerShellAnalyzer.App.Views;

public partial class DocumentEditorView
{
    internal bool CanEditLines => IsActivePane && _attachedDocument is not null && !Editor.IsReadOnly &&
        Editor.TextArea.Selection is not RectangleSelection;

    internal (int Anchor, int Caret) LineSelection
    {
        get
        {
            var caret = Editor.CaretOffset;
            var segment = Editor.TextArea.Selection.SurroundingSegment;
            return (segment is not { Length: > 0 } ? caret :
                caret == segment.Offset ? segment.EndOffset : segment.Offset, caret);
        }
    }

    private bool TryHandleLineEditingKey(KeyEventArgs e)
    {
        var action = (e.Key, e.KeyModifiers) switch
        {
            (Key.Up, KeyModifiers.Alt) => EditorLineAction.MoveUp,
            (Key.Down, KeyModifiers.Alt) => EditorLineAction.MoveDown,
            (Key.Up, KeyModifiers.Alt | KeyModifiers.Shift) => EditorLineAction.DuplicateUp,
            (Key.Down, KeyModifiers.Alt | KeyModifiers.Shift) => EditorLineAction.DuplicateDown,
            (Key.Delete, (KeyModifiers.Control | KeyModifiers.Shift) or (KeyModifiers.Meta | KeyModifiers.Shift)) => EditorLineAction.Delete,
            _ => (EditorLineAction?)null
        };
        if (action is not { } requested || !CanEditLines) return false;
        e.Handled = true;
        EditLines(requested);
        return true;
    }

    internal bool EditLines(EditorLineAction action)
    {
        if (!CanEditLines || _attachedDocument is not { } document || Editor.Text != document.Text) return false;
        var (anchor, caret) = LineSelection;
        var buffer = Editor.Document;
        if (EditorLineEdit.Plan(buffer, anchor, caret, action) is not { } edit) return false;

        DismissCompletion();
        EndEditorSnippet();
        using (buffer.RunUpdate())
        {
            var bookmarks = new LineBookmarkEdit(document, edit);
            // The bookmark permutation and the text share one undo entry.
            buffer.UndoStack.Push(bookmarks);
            buffer.Replace(edit.Offset, edit.Before.Length, edit.After);
            bookmarks.Redo();
        }
        RevealOffset(edit.Caret);
        Editor.TextArea.Selection = Selection.Create(Editor.TextArea, edit.Anchor, edit.Caret);
        FocusEditor();
        return true;
    }
}
