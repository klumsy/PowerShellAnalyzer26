using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    internal bool CanFindExplorerFileReferences(FileExplorerItemViewModel item) => !item.IsDirectory &&
        WorkspaceFileReferences.SupportsTarget(item.FullPath) && CaptureExplorerRow(item) is not null;

    internal ReferenceLookup? CreateExplorerFileReferenceLookup(FileExplorerItemViewModel item)
    {
        if (item.IsDirectory || !WorkspaceFileReferences.SupportsTarget(item.FullPath) || CaptureExplorerRow(item) is not { } target)
            return null;
        var root = WorkspaceFolderPath;
        var drafts = Documents.ToDictionary(
            document => new WorkspaceSymbolBuffer(document.Title, document.SourcePath, document.Text, false),
            document => (Document: document, Revision: document.TextRevision, PathRevision: document.SourcePathRevision),
            (IEqualityComparer<WorkspaceSymbolBuffer>)ReferenceEqualityComparer.Instance);
        return new(Build, Open, IsFileLookup: true);

        bool IsCurrent() => target.IsCurrent() && _activeExplorerRelocation?.Contains(item.FullPath) != true;

        async Task<WorkspaceReferences?> Build(CancellationToken token)
        {
            if (!IsCurrent()) return null;
            var sources = await _workspaceSymbolIndex.ReadSourcesAsync(root, drafts.Keys.ToArray(), token, includeManifests: true);
            if (!IsCurrent()) return null;
            var references = await WorkspaceFileReferences.FindAsync(root, item.FullPath, sources, token);
            return IsCurrent() && drafts.Values.All(draft => Documents.Contains(draft.Document) &&
                draft.Document.TextRevision == draft.Revision && draft.Document.SourcePathRevision == draft.PathRevision) ? references : null;
        }

        async Task<WorkspaceSymbolNavigation?> Open(WorkspaceReferences result, WorkspaceReference entry, CancellationToken token)
        {
            if (!CanOpen() || !result.Entries.Any(site => ReferenceEquals(site, entry)) ||
                result.AnchorWitness is not { } targetProof || !await targetProof.IsCurrentAsync(token) || !CanOpen()) return null;

            if (entry.Source.Buffer is { } buffer)
            {
                if (!drafts.TryGetValue(buffer, out var draft) || !Documents.Contains(draft.Document) ||
                    draft.Document.TextRevision != draft.Revision || draft.Document.SourcePathRevision != draft.PathRevision) return null;
                var point = CaptureSourceNavigationPoint();
                draft.Document.KeepOpen();
                SelectedDocument = draft.Document;
                SetCaret(draft.Document);
                RecordSourceJump(point, draft.Document, entry.Offset);
                return new(draft.Document, entry.Offset);
            }

            if (entry.Source.Path is not { } path) return null;
            DocumentTabViewModel? opened = null;
            var success = await OpenDocumentFromPathAsync(path, token, CanOpen, text => text == entry.Source.Text,
                document => { opened = document; SetCaret(document); },
                async readToken => await _workspaceTextSearch.ReadSourceAsync(root, path, readToken) is { } text &&
                    await targetProof.IsCurrentAsync(readToken) ? text : null, recordSourceJump: true);
            return success && opened is not null ? new(opened, entry.Offset) : null;

            bool CanOpen() => !token.IsCancellationRequested && IsCurrent() &&
                (entry.Source.Path is not { } source || _activeExplorerRelocation?.Contains(source) != true);

            void SetCaret(DocumentTabViewModel document)
            {
                document.CaretOffset = entry.Offset;
                document.CaretLine = entry.Line;
                document.CaretColumn = entry.Column;
            }
        }
    }

    internal sealed record ReferenceLookup(Func<CancellationToken, Task<WorkspaceReferences?>> Build,
        Func<WorkspaceReferences, WorkspaceReference, CancellationToken, Task<WorkspaceSymbolNavigation?>> Open,
        bool IsFileLookup = false);
}
