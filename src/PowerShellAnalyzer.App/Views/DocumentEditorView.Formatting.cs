using Avalonia.VisualTree;
using AvaloniaEdit.Document;
using AvaloniaEdit.Editing;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.Views;

public partial class DocumentEditorView
{
    private FormatRequest? _formatRequest;

    internal async Task FormatEditorAsync(bool selectionOnly)
    {
        if (DataContext is not DocumentTabViewModel document || Editor.IsReadOnly ||
            this.FindAncestorOfType<MainWindow>()?.DataContext is not MainWindowViewModel owner ||
            !ReferenceEquals(owner.SelectedDocument, document)) return;
        if (document.SourcePath is { } path && !IsPowerShellFile(path))
        {
            owner.StatusText = "Formatting is available for PowerShell documents.";
            return;
        }
        if (Editor.TextArea.Selection is RectangleSelection || selectionOnly && Editor.SelectionLength == 0)
        {
            owner.StatusText = "Select a continuous range of PowerShell code to format a selection.";
            return;
        }

        CancelFormatting();
        using var request = new CancellationTokenSource();
        var token = request.Token;
        var buffer = Editor.Document;
        var version = buffer.Version;
        var text = Editor.Text;
        var revision = document.TextRevision;
        var pathRevision = document.SourcePathRevision;
        var start = Editor.SelectionStart;
        var length = Editor.SelectionLength;
        var caret = Editor.CaretOffset;
        var context = _formatRequest = new(request, start, length, caret);
        owner.PropertyChanged += OnOwnerChanged;
        try
        {
            var result = await owner.FormatEditorSourceAsync(text, selectionOnly ? new(start, length) : null, token);
            if (token.IsCancellationRequested || !ReferenceEquals(_formatRequest, context) ||
                !ReferenceEquals(Editor.Document, buffer) || !ReferenceEquals(buffer.Version, version) ||
                !ReferenceEquals(DataContext, document) || !ReferenceEquals(owner.SelectedDocument, document) || !IsEffectivelyVisible ||
                document.TextRevision != revision || document.SourcePathRevision != pathRevision ||
                Editor.SelectionStart != start || Editor.SelectionLength != length || Editor.CaretOffset != caret)
                return;

            if (result is { Status: ScriptFormatStatus.Formatted, Edits.Count: > 0 } && ValidEdits(text, result.Edits))
            {
                _formatRequest = null;
                var caretAnchor = Anchor(caret, AnchorMovementType.AfterInsertion);
                var left = Anchor(start, AnchorMovementType.AfterInsertion);
                var right = Anchor(start + length, AnchorMovementType.BeforeInsertion);
                using (buffer.RunUpdate())
                    foreach (var edit in result.Edits.Reverse()) buffer.Replace(edit.Offset, edit.Length, edit.Text);
                Editor.CaretOffset = caretAnchor.Offset;
                if (length > 0)
                {
                    // Keep the original selection direction and avoid newly inserted edge whitespace.
                    var first = Math.Min(left.Offset, right.Offset);
                    var last = Math.Max(left.Offset, right.Offset);
                    var anchor = caret <= start ? last : first;
                    var active = caret <= start ? first : last;
                    Editor.CaretOffset = active;
                    Editor.TextArea.Selection = Selection.Create(Editor.TextArea, anchor, active);
                }
                owner.StatusText = selectionOnly ? "Formatted selected lines. The script was not run or saved." :
                    "Formatted the PowerShell document. The script was not run or saved.";
                return;
            }

            owner.StatusText = result.Status switch
            {
                ScriptFormatStatus.AlreadyFormatted => "Already formatted.",
                ScriptFormatStatus.InvalidSyntax => "Fix PowerShell syntax errors before formatting. Nothing was changed.",
                ScriptFormatStatus.InvalidSelection => "Select a valid range to format a selection.",
                ScriptFormatStatus.TooLarge => "The document exceeds the formatting limit. Nothing was changed.",
                _ => "Could not verify a syntax-preserving format. Nothing was changed."
            };
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally
        {
            if (ReferenceEquals(_formatRequest, context)) _formatRequest = null;
            owner.PropertyChanged -= OnOwnerChanged;
        }

        void OnOwnerChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(MainWindowViewModel.SelectedDocument)) request.Cancel();
        }

        TextAnchor Anchor(int offset, AnchorMovementType movement)
        {
            var anchor = buffer.CreateAnchor(offset);
            anchor.MovementType = movement;
            anchor.SurviveDeletion = true;
            return anchor;
        }
    }

    private void CancelFormatting()
    {
        var request = _formatRequest;
        _formatRequest = null;
        request?.Cancellation.Cancel();
    }

    private void CancelFormattingIfPositionChanged()
    {
        if (_formatRequest is { } request && (Editor.SelectionStart != request.Start ||
            Editor.SelectionLength != request.Length || Editor.CaretOffset != request.Caret)) CancelFormatting();
    }

    private sealed record FormatRequest(CancellationTokenSource Cancellation, int Start, int Length, int Caret);

    private static bool IsPowerShellFile(string path) => Path.GetExtension(path).ToLowerInvariant() is ".ps1" or ".psm1" or ".psd1";

    private static bool ValidEdits(string source, IReadOnlyList<ScriptWhitespaceEdit> edits)
    {
        var end = 0;
        foreach (var edit in edits)
        {
            if (edit.Offset < end || edit.Length < 0 || edit.Offset > source.Length - edit.Length ||
                source.AsSpan(edit.Offset, edit.Length).IndexOfAnyExcept(' ', '\t') >= 0 ||
                edit.Text.AsSpan().IndexOfAnyExcept(' ', '\t') >= 0) return false;
            end = edit.Offset + edit.Length;
        }
        return true;
    }
}
