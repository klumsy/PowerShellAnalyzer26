using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaEdit.Editing;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class DocumentEditorView
{
    private long _viewportRequest;
    private bool _viewportRestorePending;

    private void WireEditorViewState()
    {
        Editor.AddHandler(KeyDownEvent, (_, _) => CancelViewportRestore(), RoutingStrategies.Tunnel);
        Editor.AddHandler(PointerPressedEvent, (_, _) => CancelViewportRestore(), RoutingStrategies.Tunnel);
        Editor.AddHandler(PointerWheelChangedEvent, (_, _) => CancelViewportRestore(), RoutingStrategies.Tunnel);
        Editor.TextArea.SelectionChanged += (_, _) => NotifyEditorViewChanged();
        Editor.TextArea.TextView.ScrollOffsetChanged += (_, _) => NotifyEditorViewChanged();
    }

    private void NotifyEditorViewChanged()
    {
        if (!_syncingFromViewModel && !_viewportRestorePending && SplitHost?.IsSyncingBuffer != true &&
            _attachedDocument is not null && TopLevel.GetTopLevel(this)?.DataContext is MainWindowViewModel
                { WorkspaceCrashRecoveryEnabled: true, IsRestoringWorkspaceSession: false } owner)
            owner.NoteEditorViewportOrSelectionChanged();
    }

    internal void StashEditorViewState()
    {
        if (_viewportRestorePending || !IsVisible || Editor.Bounds.Height <= 0 ||
            _attachedDocument is not { } document || Editor.Text != document.Text) return;

        var buffer = Editor.Document;
        var caret = Editor.CaretOffset;
        var selection = Editor.TextArea.Selection;
        var simple = !selection.IsEmpty && selection is not RectangleSelection;
        var view = Editor.TextArea.TextView;
        var saved = new EditorPaneViewState(document.TextRevision, document.CaretOffset, caret,
            simple ? buffer.GetOffset(selection.StartPosition.Location) : caret,
            simple ? buffer.GetOffset(selection.EndPosition.Location) : caret,
            view.HorizontalOffset, view.VerticalOffset);

        if (IsSecondaryPane) document.SecondaryEditorViewState = saved;
        else document.PrimaryEditorViewState = saved;
    }

    private EditorPaneViewState? ReadEditorViewState()
    {
        if (_attachedDocument is not { } document) return null;
        var saved = IsSecondaryPane ? document.SecondaryEditorViewState : document.PrimaryEditorViewState;
        return saved is not null && saved.Revision == document.TextRevision &&
            (!IsActivePane || saved.DocumentCaret == document.CaretOffset) ? saved : null;
    }

    internal void RestoreVisibleViewport()
    {
        if (ReadEditorViewState() is { } saved) QueueViewportRestore(saved);
    }

    private void QueueViewportRestore(EditorPaneViewState? saved)
    {
        if (_attachedDocument is not { } document) return;
        var request = ++_viewportRequest;
        var revision = document.TextRevision;
        _viewportRestorePending = true;
        Dispatcher.UIThread.Post(() =>
        {
            if (request != _viewportRequest) return;
            _viewportRestorePending = false;
            if (!ReferenceEquals(document, _attachedDocument) || revision != document.TextRevision ||
                !IsEffectivelyVisible || !this.IsAttachedToVisualTree()) return;

            // Apply after layout measures the new buffer, so a short preceding tab cannot clamp the saved offset.
            var scroll = (IScrollable)Editor.TextArea.TextView;
            scroll.Offset = saved is null ? default : new Vector(saved.HorizontalOffset, saved.VerticalOffset);
            if (saved is null) Editor.TextArea.Caret.BringCaretToView();
        }, DispatcherPriority.Loaded);
    }

    private void CancelViewportRestore()
    {
        if (!_viewportRestorePending) return;
        _viewportRestorePending = false;
        _viewportRequest++;
    }
}
