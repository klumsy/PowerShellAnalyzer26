using System.ComponentModel;
using Avalonia.Input;
using Avalonia.VisualTree;
using AvaloniaEdit.Editing;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class DocumentEditorView
{
    private CancellationTokenSource? _delimiterRequest;

    private bool TryHandleDelimiterKey(KeyEventArgs e)
    {
        if (e.Key is Key.Oem5 or Key.OemBackslash && e.KeyModifiers is KeyModifiers.Control or KeyModifiers.Meta)
        {
            e.Handled = true;
            _ = NavigateMatchingDelimiterAsync(select: false);
            return true;
        }

        if (e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None &&
            _delimiterRequest is { IsCancellationRequested: false } request)
        {
            e.Handled = true;
            request.Cancel();
            return true;
        }
        return false;
    }

    internal async Task NavigateMatchingDelimiterAsync(bool select)
    {
        _delimiterRequest?.Cancel();
        if (DataContext is not DocumentTabViewModel document || Editor.Document is not { } editorDocument ||
            this.FindAncestorOfType<MainWindow>() is not { DataContext: MainWindowViewModel owner } ||
            !ReferenceEquals(owner.SelectedDocument, document) || !FocusEditor())
        {
            return;
        }

        DismissCompletion();
        DismissSignatureHelp();
        DismissDataTip();
        CancelAliasExpansion();
        _definitionRequest?.Cancel();
        var caret = Editor.CaretOffset;
        var text = editorDocument.Text;
        var version = editorDocument.Version;
        using var request = new CancellationTokenSource();
        _delimiterRequest = request;
        DataContextChanged += Cancel;
        DetachedFromVisualTree += Cancel;
        Editor.DocumentChanged += Cancel;
        Editor.TextChanged += Cancel;
        Editor.TextArea.LostFocus += Cancel;
        Editor.TextArea.Caret.PositionChanged += Cancel;
        Editor.TextArea.SelectionChanged += Cancel;
        owner.PropertyChanged += OnOwnerChanged;

        try
        {
            var match = await owner.FindEditorDelimiterAsync(text, caret, request.Token);
            if (request.IsCancellationRequested || !ReferenceEquals(_delimiterRequest, request) ||
                !ReferenceEquals(owner.SelectedDocument, document) || !ReferenceEquals(DataContext, document) ||
                !ReferenceEquals(Editor.Document, editorDocument) || !ReferenceEquals(editorDocument.Version, version) ||
                Editor.CaretOffset != caret || !Editor.TextArea.IsFocused)
            {
                return;
            }
            if (match is null)
            {
                owner.StatusText = "No matching PowerShell delimiter at the caret.";
                return;
            }

            EndEditorSnippet();
            if (select)
            {
                var destination = match.FromOpening ? match.EndOffset : match.OpenOffset;
                var anchor = match.FromOpening ? match.OpenOffset : match.EndOffset;
                RevealOffset(match.DestinationOffset);
                Editor.CaretOffset = destination;
                Editor.TextArea.Selection = Selection.Create(Editor.TextArea, anchor, destination);
                Editor.TextArea.Caret.BringCaretToView();
                owner.StatusText = "Selected the matching PowerShell delimiters.";
            }
            else
            {
                owner.RecordSourceJump(new(document, caret), document, match.DestinationOffset);
                Editor.Select(match.DestinationOffset, 0);
                RevealOffset(match.DestinationOffset);
                owner.StatusText = $"Matching delimiter at line {Editor.TextArea.Caret.Line}, column {Editor.TextArea.Caret.Column}.";
            }
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested)
        {
        }
        finally
        {
            DataContextChanged -= Cancel;
            DetachedFromVisualTree -= Cancel;
            Editor.DocumentChanged -= Cancel;
            Editor.TextChanged -= Cancel;
            Editor.TextArea.LostFocus -= Cancel;
            Editor.TextArea.Caret.PositionChanged -= Cancel;
            Editor.TextArea.SelectionChanged -= Cancel;
            owner.PropertyChanged -= OnOwnerChanged;
            if (ReferenceEquals(_delimiterRequest, request))
            {
                _delimiterRequest = null;
            }
        }

        void Cancel(object? sender, EventArgs args) => request.Cancel();
        void OnOwnerChanged(object? sender, PropertyChangedEventArgs args)
        {
            if (args.PropertyName == nameof(MainWindowViewModel.SelectedDocument))
            {
                request.Cancel();
            }
        }
    }
}
