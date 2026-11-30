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
        return new WorkspaceTextSearchViewModel(root, scopePath, FindAsync, IsCurrent, CaptureOpenBuffers, OpenAsync);

        bool IsCurrent() => !_isDisposing && root == WorkspaceFolderPath &&
            workspaceRequest == Volatile.Read(ref _workspaceOpenRequest) && row?.IsCurrent() != false &&
            (anchor is null || ReferenceEquals(_folderSearchRoot, anchor)) && isOriginCurrent();

        Task<WorkspaceTextSearchResults> FindAsync(string query, bool matchCase, IReadOnlyList<WorkspaceTextBuffer> buffers,
            CancellationToken token) => anchor is null
            ? _workspaceTextSearch.FindAsync(root, query, matchCase, buffers, token)
            : anchor.FindAsync(scopePath!, query, matchCase, buffers, token);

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
            if (anchor is not null)
            {
                var source = await anchor.ReadSourceAsync(scopePath!, match.FullPath, token);
                if (source is null || !isRequestCurrent()) return null;
                var candidates = FindFolderTabs(match.FullPath, source.CanonicalPath);
                if (candidates.Length > 1) return null;
                var existing = candidates.SingleOrDefault();
                var path = source.CanonicalPath;
                // Never select or silently rebind an existing alias-backed tab.
                if (existing is not null && !PathsEqual(existing.SourcePath, path)) return null;
                if (!await OpenDocumentFromPathAsync(path, token, CanApplyScoped,
                        text => (offset = match.LocateIn(text)) is not null, SelectMatch,
                        _ => Task.FromResult<string?>(source.Text)))
                {
                    return null;
                }
                return selected;

                bool CanApplyScoped()
                {
                    if (!isRequestCurrent()) return false;
                    var current = FindFolderTabs(match.FullPath, source.CanonicalPath);
                    if (existing is null) return !match.FromOpenBuffer && current.Length == 0;
                    if (current.Length != 1 || !ReferenceEquals(current[0], existing) || !PathsEqual(existing.SourcePath, path) ||
                        !string.Equals(existing.LastSavedText, source.Text, StringComparison.Ordinal))
                    {
                        return false;
                    }
                    return match.OpenBuffer is { } buffer
                        ? captured.TryGetValue(buffer, out var original) && ReferenceEquals(original, existing) &&
                            PathsEqual(buffer.FullPath, path) && buffer.IsDirty == existing.IsDirty &&
                            string.Equals(buffer.Text, existing.Text, StringComparison.Ordinal)
                        : !match.FromOpenBuffer && string.Equals(existing.Text, source.Text, StringComparison.Ordinal);
                }
            }

            // A closed buffer can never be replaced by whatever is currently on disk.
            return await OpenDocumentFromPathAsync(match.FullPath, token,
                () => IsCurrent() && isRequestCurrent() && (!match.FromOpenBuffer || Documents.Any(document => PathsEqual(document.SourcePath, match.FullPath))),
                text => (offset = match.LocateIn(text)) is not null,
                SelectMatch, readToken => _workspaceTextSearch.ReadSourceAsync(root, match.FullPath, readToken))
                ? selected : null;

            void SelectMatch(DocumentTabViewModel document)
            {
                selected = document;
                document.CaretLine = match.Line;
                document.CaretColumn = match.Column;
                document.CaretOffset = offset!.Value;
            }
        }

        DocumentTabViewModel[] FindFolderTabs(string logical, string canonical) => Documents.Where(document =>
            PathsEqual(document.SourcePath, logical) || PathsEqual(document.SourcePath, canonical)).ToArray();
    }
}
