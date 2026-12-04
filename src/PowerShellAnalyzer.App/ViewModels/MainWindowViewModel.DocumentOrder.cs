namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    private bool _movingDocumentTab;
    internal long DocumentTabOrderVersion { get; private set; }

    private void TrackDocumentTabOrder() => Documents.CollectionChanged += (_, change) =>
    {
        DocumentTabOrderVersion++;
        RetireDocumentVisits(change);
    };

    internal bool CanArrangeDocumentTabs => !_isDisposing && !_documentFileOperationInProgress && !_movingDocumentTab;

    internal bool TryToggleDocumentPin(DocumentTabViewModel document)
    {
        if (!CanArrangeDocumentTabs || Documents.IndexOf(document) is not (>= 0 and var from)) return false;
        SetDocumentPin(document, from, !document.IsPinned);
        return true;
    }

    private void SetDocumentPin(DocumentTabViewModel document, int from, bool pin)
    {
        if (document.IsPinned == pin) return;
        var pinnedCount = Documents.TakeWhile(tab => tab.IsPinned).Count();
        DocumentTabOrderVersion++;
        document.IsPinned = pin;
        MoveDocumentTab(from, pin ? pinnedCount : pinnedCount - 1);
        StatusText = pin ? $"Pinned {document.Title}." : $"Unpinned {document.Title}.";
    }

    internal bool CanMoveDocumentTab(DocumentTabViewModel document, DocumentTabViewModel anchor, bool after) =>
        CanArrangeDocumentTabs && FindDocumentDestination(document, anchor, after) is not null;

    internal bool TryMoveDocumentTab(DocumentTabViewModel document, DocumentTabViewModel anchor, bool after)
    {
        if (!CanArrangeDocumentTabs || FindDocumentDestination(document, anchor, after) is not { } move) return false;
        document.KeepOpen();
        MoveDocumentTab(move.From, move.To);
        StatusText = $"Moved {document.Title}.";
        return true;
    }

    internal DocumentTabViewModel? FindDocumentTabNeighbor(DocumentTabViewModel document, int direction)
    {
        var index = Documents.IndexOf(document);
        var neighbor = index + direction;
        return index >= 0 && (uint)neighbor < (uint)Documents.Count && Documents[neighbor].IsPinned == document.IsPinned
            ? Documents[neighbor] : null;
    }

    private (int From, int To)? FindDocumentDestination(DocumentTabViewModel document, DocumentTabViewModel anchor, bool after)
    {
        if (ReferenceEquals(document, anchor) || document.IsPinned != anchor.IsPinned ||
            Documents.IndexOf(document) is not (>= 0 and var from) || Documents.IndexOf(anchor) is not (>= 0 and var target))
            return null;
        var insertion = target + (after ? 1 : 0);
        var to = insertion > from ? insertion - 1 : insertion;
        return to == from ? null : (from, to);
    }

    private void MoveDocumentTab(int from, int to)
    {
        if (from == to) return;
        // Ignore transient selection changes from the tab control while it consumes the Move.
        _movingDocumentTab = true;
        try { Documents.Move(from, to); }
        finally { _movingDocumentTab = false; }
        OnPropertyChanged(nameof(SelectedDocument));
    }
}
