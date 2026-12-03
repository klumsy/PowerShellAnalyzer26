using Avalonia.Input;
using Avalonia.VisualTree;
using AvaloniaEdit.Document;
using AvaloniaEdit.Editing;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.Views;

public partial class DocumentEditorView
{
    private SelectionExpansion? _selectionExpansion;
    private CancellationTokenSource? _structuralSelectionRequest;
    private bool _applyingStructuralSelection;

    private void WireStructuralSelection()
    {
        Editor.DocumentChanged += (_, _) => InvalidateStructuralSelection();
        Editor.TextChanged += (_, _) => InvalidateStructuralSelection();
        Editor.TextArea.SelectionChanged += (_, _) => InvalidateStructuralSelection();
        Editor.TextArea.Caret.PositionChanged += (_, _) => InvalidateStructuralSelection();
        Editor.TextArea.LostFocus += (_, _) => _structuralSelectionRequest?.Cancel();
        DataContextChanged += (_, _) => InvalidateStructuralSelection();
        DetachedFromVisualTree += (_, _) => InvalidateStructuralSelection();
    }

    private void InvalidateStructuralSelection()
    {
        if (_applyingStructuralSelection) return;
        _structuralSelectionRequest?.Cancel();
        _selectionExpansion = null;
    }

    private bool TryHandleStructuralSelectionKey(KeyEventArgs e)
    {
        if (e.Key == Key.A && e.KeyModifiers is (KeyModifiers.Control | KeyModifiers.Shift) or (KeyModifiers.Meta | KeyModifiers.Shift))
        {
            e.Handled = true;
            _ = SelectStructuralSourceAsync(StructuralSelectionAction.Paragraph);
        }
        else if (e.KeyModifiers == MainWindow.ExpandSelectionGesture.KeyModifiers && e.Key is Key.Left or Key.Right)
        {
            e.Handled = true;
            _ = SelectStructuralSourceAsync(e.Key == Key.Right ? StructuralSelectionAction.Expand : StructuralSelectionAction.Shrink);
        }
        else if (e is { Key: Key.Escape, KeyModifiers: KeyModifiers.None } &&
            _structuralSelectionRequest is { IsCancellationRequested: false } request)
        {
            e.Handled = true;
            request.Cancel();
        }
        return e.Handled;
    }

    internal async Task SelectStructuralSourceAsync(StructuralSelectionAction action)
    {
        _structuralSelectionRequest?.Cancel();
        if (this.FindAncestorOfType<MainWindow>()?.DataContext is not MainWindowViewModel owner ||
            DataContext is not DocumentTabViewModel document || !ReferenceEquals(owner.SelectedDocument, document) ||
            Editor.Document is not { } buffer || Editor.TextArea.Selection is RectangleSelection || !FocusEditor()) return;

        var current = CaptureSelection();
        var version = buffer.Version;
        var history = _selectionExpansion;
        if (action == StructuralSelectionAction.Shrink)
        {
            if (history is { Index: > 0 } && history.Matches(buffer, current))
                MoveWithinHistory(history, history.Index - 1);
            return;
        }

        if (action == StructuralSelectionAction.Expand && history is not null && history.Matches(buffer, current))
        {
            if (history.Index + 1 < history.Steps.Length) MoveWithinHistory(history, history.Index + 1);
            return;
        }

        _selectionExpansion = null;
        using var request = new CancellationTokenSource();
        _structuralSelectionRequest = request;
        try
        {
            var text = buffer.Text;
            if (action == StructuralSelectionAction.Paragraph)
            {
                var range = await owner.SelectParagraphAsync(document, text, buffer.GetLineByOffset(current.Caret).LineNumber, request.Token);
                if (!IsCurrent()) return;
                if (range is { Length: > 0 } selected && IsValid(selected, text.Length))
                {
                    ApplySelection(new(selected, selected.End));
                    owner.StatusText = "Selected paragraph.";
                }
                else owner.StatusText = "No selectable paragraph at the caret.";
                return;
            }

            var ranges = await owner.ExpandSourceSelectionAsync(text, current.Range, request.Token);
            if (!IsCurrent()) return;
            var steps = new List<SourceSelection> { current };
            foreach (var range in ranges)
            {
                var previous = steps[^1].Range;
                if (!IsValid(range, text.Length) || range.Length <= previous.Length || !range.Contains(previous)) continue;
                var caret = current.IsBackward ? range.Start : range.End;
                steps.Add(new(range, caret));
            }
            if (steps.Count > 1) MoveWithinHistory(new(buffer, version, steps.ToArray()), 1);
            else owner.StatusText = "No larger PowerShell selection at the caret.";
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        finally
        {
            if (ReferenceEquals(_structuralSelectionRequest, request)) _structuralSelectionRequest = null;
        }

        bool IsCurrent() => !request.IsCancellationRequested && ReferenceEquals(_structuralSelectionRequest, request) &&
            ReferenceEquals(owner.SelectedDocument, document) && ReferenceEquals(DataContext, document) &&
            Editor.TextArea.IsFocused && Editor.IsEffectivelyVisible && ReferenceEquals(Editor.Document, buffer) &&
            ReferenceEquals(buffer.Version, version) && CaptureSelection() == current;
    }

    private SourceSelection CaptureSelection() =>
        new(new(Editor.SelectionStart, Editor.SelectionStart + Editor.SelectionLength), Editor.CaretOffset);

    private static bool IsValid(ScriptSelectionRange range, int length) => range.Start >= 0 && range.End <= length && range.End > range.Start;

    private void MoveWithinHistory(SelectionExpansion history, int index)
    {
        ApplySelection(history.Steps[index]);
        history.Index = index;
        _selectionExpansion = history;
    }

    private void ApplySelection(SourceSelection selection)
    {
        _applyingStructuralSelection = true;
        try
        {
            DismissCompletion();
            DismissSignatureHelp();
            DismissDataTip();
            EndEditorSnippet();
            CancelAliasExpansion();
            if (selection.Range.Length > 0)
            {
                var anchor = selection.IsBackward ? selection.Range.End : selection.Range.Start;
                var active = selection.IsBackward ? selection.Range.Start : selection.Range.End;
                RevealOffset(selection.Caret);
                Editor.TextArea.Selection = Selection.Create(Editor.TextArea, anchor, active);
            }
            else
            {
                Editor.Select(selection.Caret, 0);
                RevealOffset(selection.Caret);
            }
        }
        finally { _applyingStructuralSelection = false; }
    }

    private readonly record struct SourceSelection(ScriptSelectionRange Range, int Caret)
    {
        public bool IsBackward => Range.Length > 0 && Caret == Range.Start;
    }

    private sealed record SelectionExpansion(TextDocument Document, ITextSourceVersion Version, SourceSelection[] Steps)
    {
        public int Index { get; set; }

        public bool Matches(TextDocument document, SourceSelection current) => ReferenceEquals(Document, document) &&
            ReferenceEquals(document.Version, Version) && Steps[Index] == current;
    }
}

internal enum StructuralSelectionAction { Paragraph, Expand, Shrink }
