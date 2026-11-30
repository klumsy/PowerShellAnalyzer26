using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    internal WorkspaceTextSearchViewModel? CreateWorkspaceTextSearch(FileExplorerItemViewModel? folder, Func<bool> isOriginCurrent)
    {
        var root = WorkspaceFolderPath;
        var workspaceRequest = Volatile.Read(ref _workspaceOpenRequest);
        var row = folder is { IsDirectory: true } ? CaptureExplorerRow(folder) : null;
        if (folder is not null && row is null) return null;
        return new WorkspaceTextSearchViewModel(root, folder?.FullPath, _workspaceTextSearch, IsCurrent, CaptureOpenBuffers, OpenAsync);

        bool IsCurrent() => !_isDisposing && root == WorkspaceFolderPath &&
            workspaceRequest == Volatile.Read(ref _workspaceOpenRequest) && row?.IsCurrent() != false && isOriginCurrent();

        IReadOnlyList<WorkspaceTextBuffer> CaptureOpenBuffers() => Documents
            .Where(document => document.SourcePath is not null)
            .Select(document => new WorkspaceTextBuffer(document.SourcePath!, document.Text, document.IsDirty)).ToArray();

        async Task<bool> OpenAsync(WorkspaceTextMatch match, Func<bool> isRequestCurrent, CancellationToken token)
        {
            if (folder is not null)
            {
                // An already open tab bypasses the disk reader. Require its path to still be eligible, too.
                var path = match.FullPath;
                if (GetWorkspaceFileSegments(folder.FullPath, path) is not { } segments ||
                    !PathsEqual(Path.Combine(folder.FullPath, Path.Combine(segments)), path) ||
                    !await _workspaceFileDiscovery.CanOpenAsync(root, path, token))
                {
                    return false;
                }
            }

            int? offset = null;
            // A closed buffer can never be replaced by whatever is currently on disk.
            return await OpenDocumentFromPathAsync(match.FullPath, token,
                () => IsCurrent() && isRequestCurrent() && (!match.FromOpenBuffer || Documents.Any(document => PathsEqual(document.SourcePath, match.FullPath))),
                text => (offset = match.LocateIn(text)) is not null,
                document =>
                {
                    document.CaretLine = match.Line;
                    document.CaretColumn = match.Column;
                    document.CaretOffset = offset!.Value;
                },
                readToken => _workspaceTextSearch.ReadSourceAsync(root, match.FullPath, readToken));
        }
    }
}
