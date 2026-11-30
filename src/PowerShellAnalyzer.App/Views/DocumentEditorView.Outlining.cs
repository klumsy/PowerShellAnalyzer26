using AvaloniaEdit.Document;
using AvaloniaEdit.Folding;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.Views;

public partial class DocumentEditorView
{
    private FoldingManager? _foldingManager;
    private readonly List<(TextAnchor Start, ScriptFoldKind Kind)> _unresolvedCollapses = [];

    private void InstallOutlining() => _foldingManager ??= FoldingManager.Install(Editor.TextArea);

    private void ResetOutline()
    {
        _foldingManager?.Clear();
        _unresolvedCollapses.Clear();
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
                var anchor = Editor.Document.CreateAnchor(old.StartOffset);
                anchor.MovementType = AnchorMovementType.AfterInsertion;
                _unresolvedCollapses.Add((anchor, (ScriptFoldKind)old.Tag!));
            }

            manager.RemoveFolding(old);
        }
    }

    private void RevealDebuggerCaret()
    {
        if (_attachedDocument is { } document && Editor.Text == document.Text)
        {
            RevealOffset(document.CaretOffset);
        }
    }

    private void RevealOffset(int offset)
    {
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
    }
}
