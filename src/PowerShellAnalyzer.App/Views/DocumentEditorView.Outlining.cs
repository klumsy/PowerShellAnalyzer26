using Avalonia.Input;
using Avalonia.VisualTree;
using AvaloniaEdit.Document;
using AvaloniaEdit.Folding;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.Views;

public partial class DocumentEditorView
{
    private FoldingManager? _foldingManager;
    private readonly List<(TextAnchor Start, ScriptFoldKind Kind)> _unresolvedCollapses = [];
    private bool _restoreOutlineViewState = true;

    private void InstallOutlining()
    {
        if (_foldingManager is null)
        {
            _foldingManager = FoldingManager.Install(Editor.TextArea);
            if (Editor.TextArea.LeftMargins.OfType<FoldingMargin>().FirstOrDefault() is { } margin)
            {
                margin.FoldingMarkerBrush = EditorLineNumberBrush;
                margin.FoldingMarkerBackgroundBrush = EditorCurrentLineBrush;
                margin.SelectedFoldingMarkerBrush = EditorForegroundBrush;
                margin.SelectedFoldingMarkerBackgroundBrush = EditorSelectionBrush;
            }
        }
    }

    internal void ResetOutline()
    {
        _restoreOutlineViewState = true;
        _foldingManager?.Clear();
        _unresolvedCollapses.Clear();
    }

    internal void StashOutlineViewState()
    {
        if (!_restoreOutlineViewState && _foldingManager is { } manager &&
            _attachedDocument is { } document && Editor.Text == document.Text)
        {
            var collapsed = manager.AllFoldings.Where(static section => section.IsFolded)
                .Select(section => (section.StartOffset, (ScriptFoldKind)section.Tag!)).ToHashSet();
            collapsed.UnionWith(_unresolvedCollapses.Where(item => !item.Start.IsDeleted)
                .Select(item => (item.Start.Offset, item.Kind)));
            document.SetOutlineViewState(IsSecondaryPane, collapsed);
        }
    }

    private void ApplyOutline()
    {
        if (_foldingManager is not { } manager || _attachedDocument is not { Outline: { } outline } document ||
            outline.Revision != document.TextRevision || Editor.Text != document.Text)
        {
            return;
        }

        // AvaloniaEdit moves existing sections with edits; retain them by current opener and kind.
        var existing = manager.AllFoldings.ToLookup(section => (section.StartOffset, (ScriptFoldKind)section.Tag!));
        var unresolved = _unresolvedCollapses.Where(item => !item.Start.IsDeleted)
            .ToLookup(item => (item.Start.Offset, item.Kind));
        var retained = new HashSet<FoldingSection>();
        var restored = new HashSet<TextAnchor>();
        var stashed = _restoreOutlineViewState && document.GetOutlineViewState(IsSecondaryPane) is { } state && state.Revision == outline.Revision
            ? state.Collapsed.ToHashSet() : null;
        _restoreOutlineViewState = false;

        foreach (var fold in outline.Folds)
        {
            var key = (fold.StartOffset, fold.Kind);
            var section = existing[key].FirstOrDefault();
            if (section is null)
            {
                section = manager.CreateFolding(fold.StartOffset, fold.EndOffset);
                section.Tag = fold.Kind;
                var saved = unresolved[key].FirstOrDefault().Start;
                if (saved is not null)
                {
                    restored.Add(saved);
                    // Don't re-hide the code the user is editing.
                    section.IsFolded = Editor.CaretOffset <= fold.StartOffset || Editor.CaretOffset >= fold.EndOffset;
                }
                else if (stashed?.Remove(key) == true)
                {
                    var containsCaret = Editor.CaretOffset > fold.StartOffset && Editor.CaretOffset < fold.EndOffset;
                    if (containsCaret && !IsActivePane) MoveCaretOutOfFold(section);
                    section.IsFolded = !containsCaret || !IsActivePane;
                }
            }
            else
            {
                section.EndOffset = fold.EndOffset;
            }

            section.Title = fold.Title;
            retained.Add(section);
        }

        _unresolvedCollapses.RemoveAll(item => !outline.HasIncompleteInput || item.Start.IsDeleted ||
            restored.Contains(item.Start));
        foreach (var old in existing.SelectMany(group => group))
        {
            if (retained.Contains(old))
            {
                continue;
            }

            if (old.IsFolded && outline.HasIncompleteInput)
            {
                // An unfinished quoted token can temporarily hide a real opener from the parser.
                // Remember the choice, not a stale visible fold that could hide unrelated text.
                RememberUnresolvedCollapse(old.StartOffset, (ScriptFoldKind)old.Tag!);
            }

            manager.RemoveFolding(old);
        }

        if (outline.HasIncompleteInput && stashed is not null)
        {
            foreach (var (offset, kind) in stashed)
            {
                RememberUnresolvedCollapse(offset, kind);
            }
        }
        StashOutlineViewState();
    }

    private void RememberUnresolvedCollapse(int offset, ScriptFoldKind kind)
    {
        var anchor = Editor.Document.CreateAnchor(offset);
        anchor.MovementType = AnchorMovementType.AfterInsertion;
        _unresolvedCollapses.Add((anchor, kind));
    }

    private bool TryHandleOutlineKey(KeyEventArgs e)
    {
        if (e.Key != Key.J || e.KeyModifiers is not ((KeyModifiers.Control | KeyModifiers.Shift) or
                                                    (KeyModifiers.Meta | KeyModifiers.Shift)))
        {
            return false;
        }

        e.Handled = true;
        ApplyOutlineAction(EditorOutlineAction.ToggleAtCaret);
        return true;
    }

    internal bool ApplyOutlineAction(EditorOutlineAction action)
    {
        if (_foldingManager is not { } manager || _attachedDocument is not { Outline: { } outline } document ||
            outline.Revision != document.TextRevision || Editor.Text != document.Text)
        {
            return false;
        }

        if (action == EditorOutlineAction.ExpandAll)
        {
            _unresolvedCollapses.Clear();
            foreach (var section in manager.AllFoldings)
            {
                section.IsFolded = false;
            }
            StashOutlineViewState();
            return true;
        }

        var caret = Editor.CaretOffset;
        var containing = manager.GetFoldingsContaining(caret)
            .Where(fold => caret < fold.EndOffset).OrderBy(fold => fold.StartOffset).ThenByDescending(fold => fold.EndOffset)
            .ToArray();
        if (action == EditorOutlineAction.CollapseAll)
        {
            EndEditorSnippet();
            if (containing.FirstOrDefault() is { } outer)
            {
                MoveCaretOutOfFold(outer);
            }
            foreach (var section in manager.AllFoldings)
            {
                section.IsFolded = true;
            }
            StashOutlineViewState();
            return true;
        }

        // A caret can still belong to hidden text after mouse-folding. Reveal the visible ancestor first.
        var target = containing.FirstOrDefault(fold => fold.IsFolded) ?? containing.MinBy(fold => fold.Length) ??
            manager.GetNextFolding(caret);
        if (target is null || (target.StartOffset > caret &&
            target.StartOffset > Editor.Document.GetLineByOffset(caret).EndOffset))
        {
            return false;
        }

        EndEditorSnippet();
        if (!target.IsFolded)
        {
            MoveCaretOutOfFold(target);
        }
        target.IsFolded = !target.IsFolded;
        StashOutlineViewState();
        return true;
    }

    private void MoveCaretOutOfFold(FoldingSection fold)
    {
        if (Editor.CaretOffset > fold.StartOffset && Editor.CaretOffset < fold.EndOffset)
        {
            Editor.CaretOffset = fold.StartOffset;
            Editor.Select(fold.StartOffset, 0);
        }
    }

    private void RevealDebuggerCaret()
    {
        if (IsActivePane && _attachedDocument is { } document && Editor.Text == document.Text)
        {
            this.FindAncestorOfType<DocumentAreaView>()?.RequestEditorSurface();
            RevealOffset(document.CaretOffset);
        }
    }

    private void RevealOffset(int offset)
    {
        CancelViewportRestore();
        // AvaloniaEdit expands on caret movement strictly inside a fold. Explicit navigation
        // must also work with an unchanged caret or a target at the fold's opening offset.
        if (_foldingManager is { } manager)
        {
            foreach (var fold in manager.GetFoldingsContaining(offset))
            {
                if (fold.IsFolded && offset < fold.EndOffset)
                {
                    fold.IsFolded = false;
                }
            }
        }

        var location = Editor.Document.GetLocation(offset);
        Editor.CaretOffset = offset;
        Editor.ScrollTo(location.Line, location.Column);
        // AvaloniaEdit's ScrollTo can reset the horizontal offset for a distant column.
        Editor.TextArea.Caret.BringCaretToView();
    }

    private int GetFoldedHeaderEndLine(int number)
    {
        if (_foldingManager is not { } manager || Editor.Document is not { } document || number < 1 || number > document.LineCount)
        {
            return number;
        }

        var line = document.GetLineByNumber(number);
        var end = line.EndOffset;
        foreach (var section in manager.AllFoldings)
        {
            if (section.StartOffset > end)
            {
                break;
            }
            if (section.IsFolded && section.StartOffset >= line.Offset)
            {
                end = Math.Max(end, section.EndOffset);
            }
        }
        return document.GetLineByOffset(end).LineNumber;
    }
}

internal enum EditorOutlineAction
{
    ToggleAtCaret,
    CollapseAll,
    ExpandAll
}
