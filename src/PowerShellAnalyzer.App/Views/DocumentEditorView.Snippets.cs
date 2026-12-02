using Avalonia.Input;
using AvaloniaEdit.Document;
using AvaloniaEdit.Snippets;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.Views;

internal sealed record SnippetEditorTarget(DocumentTabViewModel Document, long Revision, int Offset, string Selection);

public partial class DocumentEditorView
{
    private InsertionContext? _activeSnippet;
    private TextAnchor? _snippetEnd;

    internal SnippetEditorTarget? GetSnippetEditorTarget() => DataContext is DocumentTabViewModel document
        ? new(document, document.TextRevision, Editor.SelectionStart, Editor.SelectedText) : null;

    public void InsertSnippet(SnippetDefinition definition)
    {
        if (string.IsNullOrEmpty(definition.ScriptText))
        {
            return;
        }

        EndEditorSnippet();
        CancelAliasExpansion();
        DismissCompletion();
        DismissSignatureHelp();
        var occurrences = SnippetFieldLayout.Resolve(definition);
        if (occurrences.Count == 0)
        {
            ReplaceSelection(definition.ScriptText);
            FocusEditor();
            return;
        }

        var snippet = new Snippet();
        var fields = new Dictionary<string, SnippetReplaceableTextElement>(StringComparer.Ordinal);
        var offset = 0;
        foreach (var occurrence in occurrences)
        {
            AppendText(occurrence.Offset);
            if (fields.TryGetValue(occurrence.Value, out var field))
            {
                snippet.Elements.Add(new SnippetBoundElement { TargetElement = field });
            }
            else
            {
                field = new SnippetReplaceableTextElement { Text = occurrence.Value };
                fields.Add(occurrence.Value, field);
                snippet.Elements.Add(field);
            }
            offset = occurrence.Offset + occurrence.Value.Length;
        }
        AppendText(definition.ScriptText.Length);
        using (Editor.Document.RunUpdate())
        {
            // Replace the exact editor selection before native insertion measures indentation.
            var start = Editor.SelectionStart;
            Editor.SelectedText = string.Empty;
            Editor.CaretOffset = start;
            _activeSnippet = snippet.Insert(Editor.TextArea);
            _snippetEnd = Editor.Document.CreateAnchor(_activeSnippet.InsertionPosition);
            _snippetEnd.MovementType = AnchorMovementType.AfterInsertion;
            _snippetEnd.SurviveDeletion = true;
            _activeSnippet.Deactivated += OnSnippetDeactivated;
            SnippetModeStatus.IsVisible = true;
        }
        FocusEditor();

        void AppendText(int end)
        {
            if (end > offset)
            {
                snippet.Elements.Add(new SnippetTextElement { Text = definition.ScriptText[offset..end] });
            }
        }
    }

    private bool TryHandleSnippetKey(KeyEventArgs e)
    {
        if (_activeSnippet is not { } snippet)
        {
            return false;
        }

        var fields = snippet.ActiveElements.Where(element => element.IsEditable)
            .Select(element => element.Segment).Where(segment => segment is not null).ToArray();
        var caret = Editor.CaretOffset;
        var active = Array.FindIndex(fields, field => caret >= field.Offset && caret <= field.EndOffset);
        if (active < 0 || (e.Key == Key.Space && e.KeyModifiers.HasFlag(KeyModifiers.Control)))
        {
            EndEditorSnippet();
            return false;
        }

        if (e.Key == Key.Tab && e.KeyModifiers is KeyModifiers.None or KeyModifiers.Shift)
        {
            var next = active + (e.KeyModifiers == KeyModifiers.Shift ? -1 : 1);
            if (next == fields.Length)
            {
                FinishEditorSnippet(DeactivateReason.ReturnPressed);
            }
            else if (next >= 0)
            {
                Editor.Select(fields[next].Offset, fields[next].Length);
                Editor.CaretOffset = fields[next].EndOffset;
            }
            e.Handled = true;
        }
        else if (e.KeyModifiers == KeyModifiers.None && e.Key is Key.Enter or Key.Escape)
        {
            FinishEditorSnippet(e.Key == Key.Enter ? DeactivateReason.ReturnPressed : DeactivateReason.EscapePressed);
            e.Handled = true;
        }
        return e.Handled;
    }

    private void EndEditorSnippet() => _activeSnippet?.Deactivate(new SnippetEventArgs(DeactivateReason.Unknown));

    private void FinishEditorSnippet(DeactivateReason reason)
    {
        var caret = reason == DeactivateReason.ReturnPressed ? _snippetEnd?.Offset : null;
        _activeSnippet?.Deactivate(new SnippetEventArgs(reason));
        if (caret is { } offset)
        {
            Editor.CaretOffset = offset;
        }
        Editor.Select(Editor.CaretOffset, 0);
    }

    private void OnSnippetDeactivated(object? sender, SnippetEventArgs e)
    {
        if (sender is InsertionContext snippet)
        {
            snippet.Deactivated -= OnSnippetDeactivated;
        }
        if (ReferenceEquals(_activeSnippet, sender))
        {
            _activeSnippet = null;
            _snippetEnd = null;
            SnippetModeStatus.IsVisible = false;
        }
    }
}
