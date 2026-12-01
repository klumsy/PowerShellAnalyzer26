using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    internal WorkspaceSymbolsViewModel CreateWorkspaceSymbols()
    {
        var root = CanOpenWorkspaceQuickOpen ? WorkspaceFolderPath : null;
        var request = Volatile.Read(ref _workspaceOpenRequest);
        var drafts = new Dictionary<WorkspaceSymbolBuffer, (DocumentTabViewModel Document, long Text, long Path)>(
            ReferenceEqualityComparer.Instance);
        return new(root is not null, SelectedDocument is not null, BuildAsync, OpenAsync);

        bool IsCurrent() => !_isDisposing && root == (CanOpenWorkspaceQuickOpen ? WorkspaceFolderPath : null) &&
            request == Volatile.Read(ref _workspaceOpenRequest);

        Task<WorkspaceSymbolSnapshot> BuildAsync(CancellationToken token)
        {
            drafts.Clear();
            foreach (var document in Documents)
            {
                drafts.Add(new(document.Title, document.SourcePath, document.Text, ReferenceEquals(document, SelectedDocument)),
                    (document, document.TextRevision, document.SourcePathRevision));
            }
            return _workspaceSymbolIndex.BuildAsync(root, drafts.Keys.ToArray(), token);
        }

        async Task<WorkspaceSymbolNavigation?> OpenAsync(WorkspaceSymbolEntry entry, CancellationToken token)
        {
            if (!IsCurrent() || token.IsCancellationRequested)
                return null;

            if (entry.Buffer is { } buffer)
            {
                if (!drafts.TryGetValue(buffer, out var draft) || !Documents.Contains(draft.Document) ||
                    draft.Document.TextRevision != draft.Text || draft.Document.SourcePathRevision != draft.Path ||
                    (buffer.Path is { } path && _activeExplorerRelocation?.Contains(path) == true))
                    return null;
                var origin = CaptureSourceNavigationPoint();
                draft.Document.KeepOpen();
                SelectedDocument = draft.Document;
                SelectSymbol(draft.Document);
                RecordSourceJump(origin, draft.Document, entry.Symbol.Offset);
                return new(draft.Document, entry.Symbol.Offset);
            }

            if (root is null || entry.Path is not { } filePath ||
                await _workspaceTextSearch.ReadSourceAsync(root, filePath, token) != entry.Source)
                return null;

            DocumentTabViewModel? opened = null;
            var success = await OpenDocumentFromPathAsync(filePath, token, IsCurrent, text => text == entry.Source,
                document =>
                {
                    opened = document;
                    SelectSymbol(document);
                },
                readToken => _workspaceTextSearch.ReadSourceAsync(root, filePath, readToken), recordSourceJump: true);
            return success && opened is not null ? new(opened, entry.Symbol.Offset) : null;

            void SelectSymbol(DocumentTabViewModel document)
            {
                document.CaretOffset = entry.Symbol.Offset;
                document.CaretLine = entry.Symbol.Line;
                document.CaretColumn = entry.Symbol.Column;
            }
        }
    }
}

internal sealed class WorkspaceSymbolNavigation(DocumentTabViewModel document, int offset)
{
    internal DocumentTabViewModel Document { get; } = document;
    internal int Offset { get; } = offset;
    private long TextRevision { get; } = document.TextRevision;
    private long PathRevision { get; } = document.SourcePathRevision;

    internal bool IsCurrent(MainWindowViewModel owner) => ReferenceEquals(owner.SelectedDocument, Document) &&
        owner.Documents.Contains(Document) && TextRevision == Document.TextRevision && PathRevision == Document.SourcePathRevision;
}
