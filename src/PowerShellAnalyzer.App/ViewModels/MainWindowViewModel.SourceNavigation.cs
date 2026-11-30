using System.Collections.Specialized;
using CommunityToolkit.Mvvm.Input;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    private const int SourceNavigationLimit = 64;
    private readonly List<SourceNavigationPoint> _sourceBack = [];
    private readonly List<SourceNavigationPoint> _sourceForward = [];
    private bool _canNavigateSourceBack;
    private bool _canNavigateSourceForward;

    public IRelayCommand NavigateSourceBackCommand { get; }
    public IRelayCommand NavigateSourceForwardCommand { get; }

    internal event Action<SourceNavigationPoint>? SourceNavigationRequested;

    internal sealed record SourceNavigationPoint(DocumentTabViewModel Document, int Offset);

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
        document.SourceTextEdited += (oldText, newText, edits) =>
        {
            if (!_sourceBack.Any(IsThisDocument) && !_sourceForward.Any(IsThisDocument))
            {
                return;
            }

            var changes = ComposeSourceEdits(oldText, newText, edits);
            MovePoints(_sourceBack);
            MovePoints(_sourceForward);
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
                        if (offset >= edit.Offset)
                        {
                            offset = offset >= edit.OldEnd ? offset + edit.Delta : edit.Offset + edit.Inserted.Length;
                        }
                    }
                    history[index] = point with { Offset = Math.Clamp(offset, 0, newText.Length) };
                }
            }
        };
    }
}
