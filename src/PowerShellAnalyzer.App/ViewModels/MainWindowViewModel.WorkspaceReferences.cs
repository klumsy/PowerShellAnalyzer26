using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    internal ReferenceSearch? CreateWorkspaceReferenceSearch(int caret)
    {
        if (SelectedDocument is not { } origin || SelectedRunspace is not { IsBusy: false, IsDebuggerStopped: false } runspace)
            return null;

        var root = CanOpenWorkspaceQuickOpen ? WorkspaceFolderPath : null;
        var revision = DefinitionWorkspaceRevision;
        var runspaceId = runspace.Session.ActiveLocalRunspaceId;
        var executionRevision = runspace.ExecutionRevision;
        var drafts = new Dictionary<WorkspaceSymbolBuffer, (DocumentTabViewModel Document, long Text, long Path)>(
            ReferenceEqualityComparer.Instance);
        foreach (var document in Documents)
            drafts.Add(new(document.Title, document.SourcePath, document.Text, ReferenceEquals(document, origin)),
                (document, document.TextRevision, document.SourcePathRevision));
        var openScripts = drafts.Where(entry => entry.Key.Path is not null)
            .Select(entry => new WorkspaceScriptSnapshot(entry.Key.Path!, entry.Key.Text, entry.Value.Text)).ToArray();

        return new(BuildAsync, OpenAsync);

        bool IsCurrent() => !_isDisposing && revision == DefinitionWorkspaceRevision &&
            ReferenceEquals(SelectedDocument, origin) && ReferenceEquals(SelectedRunspace, runspace) &&
            runspace.Session.ActiveLocalRunspaceId == runspaceId && !runspace.IsBusy && !runspace.IsDebuggerStopped &&
            runspace.ExecutionRevision == executionRevision &&
            Documents.Count == drafts.Count && drafts.All(entry =>
                Documents.Contains(entry.Value.Document) && entry.Value.Document.TextRevision == entry.Value.Text &&
                entry.Value.Document.SourcePathRevision == entry.Value.Path &&
                (entry.Key.Path is not { } path || _activeExplorerRelocation?.Contains(path) != true));

        async Task<WorkspaceReferences?> BuildAsync(CancellationToken token)
        {
            var catalog = await _workspaceSymbolIndex.ReadSourcesAsync(root, drafts.Keys.ToArray(), token);
            if (!IsCurrent() || catalog.Entries.FirstOrDefault(entry => entry.Buffer?.IsCurrent == true) is not { } source)
                return null;
            var result = await runspace.Session.FindWorkspaceReferencesAsync(new(root, source, caret, catalog, openScripts), token);
            return IsCurrent() ? result : null;
        }

        async Task<WorkspaceSymbolNavigation?> OpenAsync(WorkspaceReferences result, WorkspaceReference entry, CancellationToken token)
        {
            if (!IsCurrent() || !await VerifyAsync(result.AnchorWitness) || !IsCurrent() ||
                (!ReferenceEquals(result.AnchorWitness, entry.Witness) && !await VerifyAsync(entry.Witness)) ||
                !IsCurrent() || token.IsCancellationRequested)
                return null;

            if (entry.Source.Buffer is { } buffer && drafts.TryGetValue(buffer, out var draft))
            {
                var point = CaptureSourceNavigationPoint();
                draft.Document.KeepOpen();
                SelectedDocument = draft.Document;
                SetCaret(draft.Document);
                RecordSourceJump(point, draft.Document, entry.Offset);
                return new(draft.Document, entry.Offset);
            }
            if (root is null || entry.Source.Path is not { } filePath || _activeExplorerRelocation?.Contains(filePath) == true)
                return null;

            DocumentTabViewModel? opened = null;
            var success = await OpenDocumentFromPathAsync(filePath, token,
                () => IsCurrent() && _activeExplorerRelocation?.Contains(filePath) != true,
                text => text == entry.Source.Text, document =>
                {
                    opened = document;
                    SetCaret(document);
                }, readToken => _workspaceTextSearch.ReadSourceAsync(root, filePath, readToken), recordSourceJump: true);
            return success && opened is not null ? new(opened, entry.Offset) : null;

            async Task<bool> VerifyAsync(IDefinitionDiskWitness? witness) =>
                witness is null || await witness.IsCurrentAsync(token);
            void SetCaret(DocumentTabViewModel document)
            {
                document.CaretOffset = entry.Offset;
                document.CaretLine = entry.Line;
                document.CaretColumn = entry.Column;
            }
        }
    }

    internal sealed record ReferenceSearch(Func<CancellationToken, Task<WorkspaceReferences?>> Build,
        Func<WorkspaceReferences, WorkspaceReference, CancellationToken, Task<WorkspaceSymbolNavigation?>> Open);
}
