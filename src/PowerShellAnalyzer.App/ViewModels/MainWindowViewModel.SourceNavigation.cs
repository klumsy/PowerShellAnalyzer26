using System.Collections.Specialized;
using CommunityToolkit.Mvvm.Input;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    private const int SourceNavigationLimit = 64;
    private readonly List<SourceNavigationPoint> _sourceBack = [];
    private readonly List<SourceNavigationPoint> _sourceForward = [];
    private readonly List<SourceNavigationPoint> _lastEditorEdits = [];
    private bool _canNavigateSourceBack;
    private bool _canNavigateSourceForward;

    public IRelayCommand NavigateSourceBackCommand { get; }
    public IRelayCommand NavigateSourceForwardCommand { get; }
    public IRelayCommand NavigateToLastEditCommand { get; }

    internal event Action<SourceNavigationPoint>? SourceNavigationRequested;

    internal sealed record SourceNavigationPoint(DocumentTabViewModel Document, int Offset, bool? SecondaryPane = null);

    internal SourceNavigationPoint? CaptureSourceNavigationPoint() => SelectedDocument is { } document
        ? new(document, Math.Clamp(document.CaretOffset, 0, document.Text.Length)) : null;

    internal void RecordSourceJump(SourceNavigationPoint? origin, DocumentTabViewModel target, int offset)
    {
        if (_isDisposing || origin is null || !Documents.Contains(origin.Document) ||
            ReferenceEquals(origin.Document, target) && origin.Offset == offset)
        {
            return;
        }

        PushSourcePoint(_sourceBack, origin);
        _sourceForward.Clear();
        RefreshSourceNavigationState();
    }

    private void NavigateSourceHistory(bool forward)
    {
        if (_isDisposing)
        {
            return;
        }

        var source = forward ? _sourceForward : _sourceBack;
        var destination = forward ? _sourceBack : _sourceForward;
        var here = CaptureSourceNavigationPoint();
        while (source.Count != 0)
        {
            var target = source[^1];
            source.RemoveAt(source.Count - 1);
            if (!Documents.Contains(target.Document) || target == here)
            {
                continue;
            }

            if (here is not null)
            {
                PushSourcePoint(destination, here);
            }
            target.Document.CaretOffset = target.Offset;
            SelectedDocument = target.Document;
            StatusText = $"Navigated {(forward ? "forward" : "back")} to {target.Document.Title}";
            SourceNavigationRequested?.Invoke(target);
            break;
        }
        RefreshSourceNavigationState();
    }

    private void RecordEditorEdit(DocumentTabViewModel document, IReadOnlyList<SourceTextEdit> edits, int caret, bool secondaryPane)
    {
        if (_isDisposing || !ReferenceEquals(document, SelectedDocument) || edits.Count == 0) return;
        var offset = FindEditorEditOffset(edits, caret, document.Text.Length);
        _lastEditorEdits.RemoveAll(point => ReferenceEquals(point.Document, document));
        PushSourcePoint(_lastEditorEdits, new(document, offset, secondaryPane));
        NavigateToLastEditCommand.NotifyCanExecuteChanged();
    }

    internal static int FindEditorEditOffset(IReadOnlyList<SourceTextEdit> edits, int caret, int length)
    {
        if (edits.Count == 1) return Math.Clamp(edits[0].Offset + edits[0].Inserted.Length, 0, length);

        // Linked snippets and completions can edit several ranges in one transaction. Prefer
        // the changed range nearest the editing pane, not the last mirror written.
        const int maxTrackedRanges = 64;
        var bestDistance = int.MaxValue;
        var bestOffset = Math.Clamp(caret, 0, length);
        for (var index = Math.Max(0, edits.Count - maxTrackedRanges); index < edits.Count; index++)
        {
            var edit = edits[index];
            var start = edit.Offset;
            var end = start + edit.Inserted.Length;
            for (var subsequent = index + 1; subsequent < edits.Count; subsequent++)
            {
                start = RebaseOffset(start, edits[subsequent]);
                end = RebaseOffset(end, edits[subsequent]);
            }
            var candidate = Math.Clamp(caret, Math.Clamp(start, 0, length), Math.Clamp(end, 0, length));
            var distance = Math.Abs(candidate - caret);
            if (distance > bestDistance) continue;
            bestDistance = distance;
            bestOffset = candidate;
        }
        return bestOffset;
    }

    private void NavigateToLastEdit()
    {
        if (_isDisposing || _lastEditorEdits.Count == 0) return;
        var target = _lastEditorEdits[^1];
        if (!Documents.Contains(target.Document)) return;
        RecordSourceJump(CaptureSourceNavigationPoint(), target.Document, target.Offset);
        SelectedDocument = target.Document;
        StatusText = $"Returned to the last edit in {target.Document.Title}.";
        if (SourceNavigationRequested is { } reveal) reveal(target);
        else target.Document.CaretOffset = target.Offset;
    }

    private static void PushSourcePoint(List<SourceNavigationPoint> history, SourceNavigationPoint point)
    {
        if (history.Count > 0 && history[^1] == point)
        {
            return;
        }
        if (history.Count == SourceNavigationLimit)
        {
            history.RemoveAt(0);
        }
        history.Add(point);
    }

    private void RefreshSourceNavigationState()
    {
        var here = CaptureSourceNavigationPoint();
        var back = !_isDisposing && _sourceBack.Any(point => point != here);
        var forward = !_isDisposing && _sourceForward.Any(point => point != here);
        if (_canNavigateSourceBack != back)
        {
            _canNavigateSourceBack = back;
            NavigateSourceBackCommand.NotifyCanExecuteChanged();
        }
        if (_canNavigateSourceForward != forward)
        {
            _canNavigateSourceForward = forward;
            NavigateSourceForwardCommand.NotifyCanExecuteChanged();
        }
    }

    private void OnSourceNavigationDocumentsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        _sourceBack.RemoveAll(point => !Documents.Contains(point.Document));
        _sourceForward.RemoveAll(point => !Documents.Contains(point.Document));
        if (_lastEditorEdits.RemoveAll(point => !Documents.Contains(point.Document)) > 0)
            NavigateToLastEditCommand.NotifyCanExecuteChanged();
        RefreshSourceNavigationState();
    }

    private void TrackSourceNavigation(DocumentTabViewModel document)
    {
        document.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(DocumentTabViewModel.CaretOffset) && ReferenceEquals(document, SelectedDocument))
            {
                RefreshSourceNavigationState();
            }
        };
        document.SourceTextEdited += (oldText, newText, edits, editor) =>
        {
            bool rebaseLastEdit;
            if (editor is { } pane && edits is { Count: > 0 } && ReferenceEquals(document, SelectedDocument))
            {
                RecordEditorEdit(document, edits, pane.CaretOffset, pane.SecondaryPane);
                rebaseLastEdit = false;
            }
            else
            {
                rebaseLastEdit = _lastEditorEdits.Any(IsThisDocument);
            }
            if (!_sourceBack.Any(IsThisDocument) && !_sourceForward.Any(IsThisDocument) && !rebaseLastEdit)
            {
                return;
            }

            var changes = ComposeSourceEdits(oldText, newText, edits);
            MovePoints(_sourceBack);
            MovePoints(_sourceForward);
            if (rebaseLastEdit) MovePoints(_lastEditorEdits);
            RefreshSourceNavigationState();

            bool IsThisDocument(SourceNavigationPoint point) => ReferenceEquals(point.Document, document);

            void MovePoints(List<SourceNavigationPoint> history)
            {
                for (var index = 0; index < history.Count; index++)
                {
                    var point = history[index];
                    if (!IsThisDocument(point))
                    {
                        continue;
                    }

                    var offset = point.Offset;
                    foreach (var (_, _, edit) in changes)
                    {
                        // Insertions at the point retain the original character to its right.
                        offset = RebaseOffset(offset, edit);
                    }
                    history[index] = point with { Offset = Math.Clamp(offset, 0, newText.Length) };
                }
            }
        };
    }

    private static int RebaseOffset(int offset, SourceTextEdit edit) => offset < edit.Offset ? offset :
        offset >= edit.OldEnd ? offset + edit.Delta : edit.Offset + edit.Inserted.Length;
}
