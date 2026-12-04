using Avalonia.Input;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class DocumentEditorView
{
    private CancellationTokenSource? _commentHelpScaffold;

    private bool TryHandleCommentHelpKey(KeyEventArgs e)
    {
        if (e.Key == Key.D && e.KeyModifiers is (KeyModifiers.Control | KeyModifiers.Shift)
                                             or (KeyModifiers.Meta | KeyModifiers.Shift))
        {
            e.Handled = true;
            _ = InsertCommentHelpAsync(script: false);
            return true;
        }

        if (e.Key == Key.Escape && _commentHelpScaffold is not null)
        {
            CancelCommentHelpScaffold();
            e.Handled = true;
            return true;
        }

        CancelCommentHelpScaffold();
        return false;
    }

    internal async Task InsertCommentHelpAsync(bool script)
    {
        CancelCommentHelpScaffold();
        if (!Editor.TextArea.IsFocused || Editor.IsReadOnly || Editor.SelectionLength != 0 ||
            DataContext is not DocumentTabViewModel document ||
            this.FindAncestorOfType<MainWindow>() is not { DataContext: MainWindowViewModel owner } window ||
            !ReferenceEquals(owner.SelectedDocument, document) ||
            script && !document.IsPowerShellScript)
        {
            return;
        }

        CancelAliasExpansion();
        DismissCompletion();
        DismissSignatureHelp();
        DismissDataTip();
        using var request = new CancellationTokenSource();
        _commentHelpScaffold = request;
        window.Deactivated += OnWindowChanged;
        window.DataContextChanged += OnWindowChanged;
        var textDocument = Editor.Document;
        var version = textDocument.Version;
        var sourcePathRevision = document.SourcePathRevision;
        var caret = Editor.CaretOffset;
        try
        {
            var scaffold = await owner.CreateCommentHelpScaffoldAsync(textDocument.Text, caret, script, request.Token);
            if (request.IsCancellationRequested || !Editor.TextArea.IsFocused || Editor.IsReadOnly ||
                Editor.SelectionLength != 0 || Editor.CaretOffset != caret ||
                !ReferenceEquals(owner.SelectedDocument, document) || !ReferenceEquals(Editor.Document, textDocument) ||
                !ReferenceEquals(textDocument.Version, version) || document.SourcePathRevision != sourcePathRevision)
            {
                return;
            }

            if (scaffold is null)
            {
                owner.StatusText = script
                    ? "No help inserted. Script help requires a parseable, unsigned draft without existing script or parameter help."
                    : "No help inserted. Place the caret in an undocumented function in a parseable draft.";
                return;
            }

            _commentHelpScaffold = null;
            textDocument.Insert(scaffold.Offset, scaffold.Text);
            var synopsisStart = scaffold.Offset + scaffold.SynopsisOffset;
            Editor.CaretOffset = synopsisStart + scaffold.SynopsisLength;
            Editor.Select(synopsisStart, scaffold.SynopsisLength);
            Editor.TextArea.Caret.BringCaretToView();
            owner.StatusText = script ? "Script help inserted. Replace the selected synopsis."
                : "Function help inserted. Replace the selected synopsis.";
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested)
        {
        }
        finally
        {
            if (ReferenceEquals(_commentHelpScaffold, request))
            {
                _commentHelpScaffold = null;
            }

            window.Deactivated -= OnWindowChanged;
            window.DataContextChanged -= OnWindowChanged;
        }

        void OnWindowChanged(object? sender, EventArgs e) => request.Cancel();
    }

    private void CancelCommentHelpScaffold()
    {
        var request = _commentHelpScaffold;
        _commentHelpScaffold = null;
        request?.Cancel();
    }
}
