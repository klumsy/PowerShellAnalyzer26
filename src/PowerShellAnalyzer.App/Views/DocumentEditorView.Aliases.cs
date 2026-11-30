using System.ComponentModel;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class DocumentEditorView
{
    private CancellationTokenSource? _aliasExpansion;

    internal async Task ExpandAliasAtCaretAsync()
    {
        CancelAliasExpansion();
        DismissCompletion();
        if (!Editor.TextArea.IsFocused || Editor.SelectionLength != 0 ||
            DataContext is not DocumentTabViewModel document ||
            this.FindAncestorOfType<MainWindow>()?.DataContext is not MainWindowViewModel owner ||
            !ReferenceEquals(owner.SelectedDocument, document) ||
            owner.SelectedRunspace is not { } runspace)
        {
            return;
        }

        if (runspace.IsBusy || runspace.IsDebuggerStopped)
        {
            owner.StatusText = "Alias expansion requires an idle runspace.";
            return;
        }

        using var request = new CancellationTokenSource();
        _aliasExpansion = request;
        owner.PropertyChanged += OnWorkspaceChanged;
        runspace.PropertyChanged += OnRunspaceChanged;
        var textDocument = Editor.Document;
        var version = textDocument.Version;
        var caret = Editor.CaretOffset;
        try
        {
            var expansion = await runspace.Session.GetAliasExpansionAsync(textDocument.Text, caret, request.Token);
            if (request.IsCancellationRequested || !Editor.TextArea.IsFocused || Editor.SelectionLength != 0 ||
                Editor.CaretOffset != caret || !ReferenceEquals(Editor.Document, textDocument) ||
                !ReferenceEquals(textDocument.Version, version))
            {
                return;
            }

            if (expansion is null)
            {
                owner.StatusText = "Alias not expanded. Use a bare command in the selected idle runspace.";
                return;
            }

            var alias = textDocument.GetText(expansion.Offset, expansion.Length);
            using (textDocument.RunUpdate())
            {
                textDocument.Replace(expansion.Offset, expansion.Length, expansion.CommandName);
                Editor.CaretOffset = expansion.Offset + expansion.CommandName.Length;
            }

            owner.StatusText = $"Expanded {alias} to {expansion.CommandName}.";
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested)
        {
        }
        catch (InvalidOperationException) when (request.IsCancellationRequested)
        {
            // A session can close while its request is being canceled.
        }
        finally
        {
            if (ReferenceEquals(_aliasExpansion, request))
            {
                _aliasExpansion = null;
            }

            owner.PropertyChanged -= OnWorkspaceChanged;
            runspace.PropertyChanged -= OnRunspaceChanged;
        }

        void OnWorkspaceChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName is nameof(MainWindowViewModel.SelectedRunspace) or nameof(MainWindowViewModel.SelectedDocument))
            {
                request.Cancel();
            }
        }

        void OnRunspaceChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName is nameof(RunspaceTabViewModel.IsBusy) or nameof(RunspaceTabViewModel.IsDebuggerStopped))
            {
                request.Cancel();
            }
        }
    }

    private void CancelAliasExpansion() => _aliasExpansion?.Cancel();
}
