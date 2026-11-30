using System.ComponentModel;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaEdit.Document;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class DocumentEditorView
{
    private BackspaceCompletion? _backspaceCompletion;

    private void TrackCompletionBackspace(KeyEventArgs e)
    {
        if (e is not { Key: Key.Back, KeyModifiers: KeyModifiers.None } || !Editor.TextArea.Selection.IsEmpty ||
            _pausedCompletionWindowOwner is not null)
        {
            RetireBackspaceCompletion();
            return;
        }

        var caret = Editor.CaretOffset;
        if (_completionWindow is { } popup && _completionOwner is { } owner && _completionRunspace is { } runspace &&
            DataContext is DocumentTabViewModel document && caret > popup.StartOffset && caret <= popup.EndOffset)
        {
            RetireBackspaceCompletion();
            _backspaceCompletion = new(owner, runspace, document, Editor.Document, popup.StartOffset);
            owner.PropertyChanged += OnBackspaceCompletionScopeChanged;
            runspace.PropertyChanged += OnBackspaceCompletionScopeChanged;
        }
        else if (_backspaceCompletion is not { Edit: { } previous } continuing || !IsCurrentBackspaceScope(continuing) ||
            caret <= continuing.StartOffset || !WasSinglePrefixDeletion(continuing, previous))
        {
            RetireBackspaceCompletion();
            return;
        }

        var request = _backspaceCompletion;
        var edit = new BackspaceEdit(Editor.Document.Version, caret);
        request.Edit = edit;
        // Let AvalonEdit perform the normal deletion. The document's versions prove what it changed.
        Dispatcher.UIThread.Post(() => _ = RefreshAfterBackspaceAsync(request, edit), DispatcherPriority.Input);
    }

    private async Task RefreshAfterBackspaceAsync(BackspaceCompletion request, BackspaceEdit edit)
    {
        if (!ReferenceEquals(_backspaceCompletion, request) || !ReferenceEquals(request.Edit, edit))
        {
            return;
        }
        if (!IsCurrentBackspaceScope(request) || !WasSinglePrefixDeletion(request, edit))
        {
            RetireBackspaceCompletion();
            return;
        }

        try
        {
            // An open completion conveyed explicit intent for this prefix. Ask PowerShell for a fresh list;
            // the previous, narrower list cannot supply candidates that the SDK did not return.
            await ShowCompletionAsync(CompletionTrigger.Backspace);
        }
        finally
        {
            if (ReferenceEquals(_backspaceCompletion, request) && ReferenceEquals(request.Edit, edit))
            {
                RetireBackspaceCompletion();
            }
        }
    }

    private bool WasSinglePrefixDeletion(BackspaceCompletion request, BackspaceEdit edit)
    {
        if (!Editor.TextArea.Selection.IsEmpty || !ReferenceEquals(Editor.Document, request.Buffer))
        {
            return false;
        }

        using var changes = edit.Version.GetChangesTo(request.Buffer.Version).GetEnumerator();
        return changes.MoveNext() && changes.Current is { InsertionLength: 0, RemovalLength: > 0 } deletion &&
            deletion.Offset >= request.StartOffset && deletion.Offset + deletion.RemovalLength == edit.Caret &&
            Editor.CaretOffset == deletion.Offset && deletion.RemovedText.Text.AsSpan().IndexOfAny('\r', '\n') < 0 &&
            !changes.MoveNext();
    }

    private bool IsCurrentBackspaceScope(BackspaceCompletion request) => Editor.TextArea.IsFocused &&
        ReferenceEquals(Editor.Document, request.Buffer) && ReferenceEquals(DataContext, request.Document) &&
        ReferenceEquals(this.FindAncestorOfType<MainWindow>()?.DataContext, request.Owner) &&
        ReferenceEquals(request.Owner.SelectedDocument, request.Document) && ReferenceEquals(request.Owner.SelectedRunspace, request.Runspace);

    private void OnBackspaceCompletionScopeChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (string.IsNullOrEmpty(e.PropertyName) || e.PropertyName is nameof(MainWindowViewModel.SelectedDocument) or
            nameof(MainWindowViewModel.SelectedRunspace) or nameof(RunspaceTabViewModel.IsBusy) or nameof(RunspaceTabViewModel.IsDebuggerStopped))
        {
            RetireBackspaceCompletion();
        }
    }

    private void RetireBackspaceCompletion()
    {
        if (_backspaceCompletion is not { } request) return;
        _backspaceCompletion = null;
        request.Owner.PropertyChanged -= OnBackspaceCompletionScopeChanged;
        request.Runspace.PropertyChanged -= OnBackspaceCompletionScopeChanged;
    }

    private sealed record BackspaceCompletion(MainWindowViewModel Owner, RunspaceTabViewModel Runspace,
        DocumentTabViewModel Document, TextDocument Buffer, int StartOffset)
    {
        public BackspaceEdit? Edit { get; set; }
    }

    private sealed record BackspaceEdit(ITextSourceVersion Version, int Caret);
}
