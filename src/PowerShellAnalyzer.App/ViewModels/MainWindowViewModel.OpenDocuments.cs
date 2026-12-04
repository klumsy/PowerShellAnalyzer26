using System.Collections.Specialized;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    private readonly List<DocumentTabViewModel> _recentDocumentTabs = [];

    internal bool CanSwitchDocuments => !_isDisposing && !_documentFileOperationInProgress && Documents.Count > 0;

    private void RecordDocumentVisit(DocumentTabViewModel? document)
    {
        if (document is null || _isDisposing || ReferenceEquals(_recentDocumentTabs.FirstOrDefault(), document)) return;
        _recentDocumentTabs.Remove(document);
        _recentDocumentTabs.Insert(0, document);
    }

    private void RetireDocumentVisits(NotifyCollectionChangedEventArgs change)
    {
        if (change.Action == NotifyCollectionChangedAction.Reset) _recentDocumentTabs.Clear();
        else if (change.Action != NotifyCollectionChangedAction.Move && change.OldItems is { } removed)
            foreach (DocumentTabViewModel tab in removed) _recentDocumentTabs.Remove(tab);
    }

    internal OpenDocumentsViewModel CreateOpenDocumentsPicker()
    {
        var remaining = Documents.ToHashSet();
        return new(_recentDocumentTabs.Concat(Documents).Where(remaining.Remove).ToArray(), SelectedDocument, WorkspaceFolderPath);
    }

    internal DocumentTabViewModel? MostRecentOtherDocument() =>
        _recentDocumentTabs.Concat(Documents).FirstOrDefault(document => !ReferenceEquals(document, SelectedDocument) && Documents.Contains(document));

    internal bool TrySwitchDocument(DocumentTabViewModel document)
    {
        if (!CanSwitchDocuments || !Documents.Contains(document)) return false;
        SelectedDocument = document;
        return ReferenceEquals(SelectedDocument, document);
    }
}
