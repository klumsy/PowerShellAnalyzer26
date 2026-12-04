using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    internal void NoteEditorViewportOrSelectionChanged() => QueueRecoveryCheckpoint();

    private static WorkspaceTabEditorView? CaptureTabEditorView(string text, long revision, EditorPaneViewState? primary,
        EditorPaneViewState? secondary)
    {
        if (text.Length > WorkspaceSession.MaxDocumentCharacters) return null;
        var left = CapturePane(primary);
        var right = CapturePane(secondary);
        return left is not null || right is not null ? new(HashSource(text), left, right) : null;

        WorkspaceEditorPane? CapturePane(EditorPaneViewState? saved)
        {
            if (saved is not { } pane || pane.Revision != revision) return null;
            var hint = new WorkspaceEditorPane(pane.Caret, pane.Anchor, pane.Active, pane.HorizontalOffset, pane.VerticalOffset);
            return IsPaneInSource(text, hint) ? hint : null;
        }
    }

    private static void RestoreTabEditorView(DocumentTabViewModel document, WorkspaceTabEditorView? editorView)
    {
        var text = document.Text;
        if (editorView is not { } saved || !saved.IsUsable() || text.Length > WorkspaceSession.MaxDocumentCharacters ||
            !string.Equals(HashSource(text), saved.SourceHash, StringComparison.OrdinalIgnoreCase)) return;

        document.PrimaryEditorViewState = ReadPane(saved.Primary);
        document.SecondaryEditorViewState = ReadPane(saved.Secondary);

        EditorPaneViewState? ReadPane(WorkspaceEditorPane? hint) => hint is not null && IsPaneInSource(text, hint)
            ? new(document.TextRevision, document.CaretOffset, hint.Caret, hint.Anchor, hint.Active,
                hint.HorizontalOffset, hint.VerticalOffset) : null;
    }

    private static bool IsPaneInSource(string text, WorkspaceEditorPane pane) => pane.IsUsable() &&
        IsPositionInSource(text, pane.Caret) && IsPositionInSource(text, pane.Anchor) && IsPositionInSource(text, pane.Active);

    private static bool IsPositionInSource(string text, int offset) => offset <= text.Length &&
        (offset == 0 || offset == text.Length ||
            !(text[offset - 1] == '\r' && text[offset] == '\n' || char.IsSurrogatePair(text, offset - 1)));
}
