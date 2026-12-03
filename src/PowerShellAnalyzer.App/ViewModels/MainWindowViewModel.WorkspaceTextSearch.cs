using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    private IWorkspaceFolderSearchRoot? _folderSearchRoot;
    internal bool CanFindInExplorerFolder => _folderSearchRoot is not null;

    internal WorkspaceTextSearchViewModel? CreateWorkspaceTextSearch(FileExplorerItemViewModel? folder, Func<bool> isOriginCurrent)
    {
        var root = WorkspaceFolderPath;
        var workspaceRequest = Volatile.Read(ref _workspaceOpenRequest);
        var row = folder is { IsDirectory: true } ? CaptureExplorerRow(folder) : null;
        var anchor = folder is not null ? _folderSearchRoot : null;
        if (folder is not null && (row is null || anchor is null)) return null;
        var captured = new Dictionary<WorkspaceTextBuffer, DocumentTabViewModel>(ReferenceEqualityComparer.Instance);
        var scopePath = folder?.FullPath;
        return new WorkspaceTextSearchViewModel(root, scopePath, FindAsync, IsCurrent, CaptureOpenBuffers,
            anchor is null ? OpenAsync : null, anchor is not null ? PreviewAsync : null);

        bool IsCurrent() => !_isDisposing && root == WorkspaceFolderPath &&
            workspaceRequest == Volatile.Read(ref _workspaceOpenRequest) && row?.IsCurrent() != false &&
            (anchor is null || ReferenceEquals(_folderSearchRoot, anchor)) && isOriginCurrent();

        Task<WorkspaceTextSearchResults> FindAsync(string query, bool matchCase, IReadOnlyList<WorkspaceTextBuffer> buffers,
            CancellationToken token, WorkspaceSearchPathFilter? files, WorkspaceRegexOptions? regex) => anchor is null
            ? _workspaceTextSearch.FindAsync(root, query, matchCase, buffers, token, files, regex)
            : anchor.FindAsync(scopePath!, query, matchCase, buffers, token, files, regex);

        IReadOnlyList<WorkspaceTextBuffer> CaptureOpenBuffers()
        {
            captured.Clear();
            foreach (var document in Documents)
            {
                if (document.SourcePath is { } path)
                    captured.Add(new(path, document.Text, document.IsDirty, document.LastSavedText), document);
            }
            return captured.Keys.ToArray();
        }

        async Task<DocumentTabViewModel?> OpenAsync(WorkspaceTextMatch match, Func<bool> isRequestCurrent, CancellationToken token)
        {
            DocumentTabViewModel? selected = null;
            int? offset = null;
            // A closed buffer can never be replaced by whatever is currently on disk.
            return await OpenDocumentFromPathAsync(match.FullPath, token,
                () => IsCurrent() && isRequestCurrent() && (!match.FromOpenBuffer || Documents.Any(document => PathsEqual(document.SourcePath, match.FullPath))),
                text => (offset = match.LocateIn(text)) is not null,
                SelectMatch, recordSourceJump: true,
                readDocumentSource: readToken => _workspaceTextSearch.ReadDocumentSourceAsync(root, match.FullPath, readToken))
                ? selected : null;

            void SelectMatch(DocumentTabViewModel document)
            {
                selected = document;
                document.CaretLine = match.Line;
                document.CaretColumn = match.Column;
                document.CaretOffset = offset!.Value;
            }
        }

        async Task<string?> PreviewAsync(WorkspaceTextMatch match, Func<bool> isRequestCurrent, CancellationToken token)
        {
            // The path may be rebound between a successful native read and this UI continuation.
            // Only preview the captured bytes; never give a scoped result an editor/Save target.
            var source = await anchor!.ReadSourceAsync(scopePath!, match.FullPath, token);
            if (source is null || !isRequestCurrent() || match.Identity != source.Identity) return null;
            if (!match.FromOpenBuffer) return source.Text;

            return match.OpenBuffer is { } buffer && captured.TryGetValue(buffer, out var document) &&
                Documents.Contains(document) && PathsEqual(document.SourcePath, buffer.FullPath) &&
                document.IsDirty == buffer.IsDirty && document.LastSavedText == source.Text && document.Text == buffer.Text
                ? buffer.Text : null;
        }
    }
}
