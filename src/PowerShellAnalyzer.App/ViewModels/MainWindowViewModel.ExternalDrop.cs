using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    internal const int DropItemLimit = 24;
    private const int DropCharacterLimit = 2 * 1024 * 1024;

    internal bool CanOpenExternalDrop => !_isDisposing && !_documentFileOperationInProgress && _activeExplorerRelocation is null;

    internal async Task OpenDroppedWorkspaceItemsAsync(IReadOnlyList<DroppedWorkspaceItem> items, CancellationToken token)
    {
        if (!CanOpenExternalDrop || token.IsCancellationRequested) return;
        if (items.Count is 0 or > DropItemLimit)
        {
            StatusText = $"Drop up to {DropItemLimit} local files and folders at a time.";
            return;
        }

        var seen = new HashSet<string>(ExplorerPathComparer);
        var paths = new List<DroppedWorkspaceItem>(items.Count);
        foreach (var item in items)
        {
            if (string.IsNullOrWhiteSpace(item.Path) || !Path.IsPathFullyQualified(item.Path) ||
                OperatingSystem.IsWindows() && item.Path.StartsWith(@"\\", StringComparison.Ordinal))
            {
                StatusText = "Drop files or folders stored on the local file system.";
                return;
            }
            try
            {
                var path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(item.Path));
                if (seen.Add(path)) paths.Add(item with { Path = path });
            }
            catch (Exception error) when (IsWorkspaceFileError(error))
            {
                StatusText = $"Could not open the dropped path: {error.Message}";
                return;
            }
        }

        var folders = paths.Where(item => item.IsDirectory).ToArray();
        if (folders.Length > 1)
        {
            StatusText = "Drop just one folder to change the workspace root.";
            return;
        }

        var selection = SelectedDocument;
        var revision = selection?.TextRevision;
        var intent = Volatile.Read(ref _sourceRunIntent);
        var workspace = Volatile.Read(ref _workspaceOpenRequest);
        if (folders is [var folder] && !PathsEqual(WorkspaceFolderPath, folder.Path))
        {
            if (!await OpenWorkspaceFolderAsync(folder.Path, token, commitIfCurrent: request =>
                {
                    if (!IsSameEditorIntent()) return false;
                    workspace = request;
                    return true;
                }))
                return;
        }

        var opened = 0;
        var failed = 0;
        string? firstError = null;
        foreach (var file in paths.Where(item => !item.IsDirectory))
        {
            if (!IsCurrent()) return;
            try
            {
                if (await OpenDocumentFromPathAsync(file.Path, token, IsCurrent,
                    onSelected: document =>
                    {
                        selection = document;
                        revision = document.TextRevision;
                        intent = Volatile.Read(ref _sourceRunIntent);
                    },
                    readDocumentSource: cancellation => ReadDroppedTextAsync(file.Path, cancellation)))
                    opened++;
            }
            catch (Exception error) when (IsWorkspaceFileError(error))
            {
                failed++;
                firstError ??= $"{Path.GetFileName(file.Path)}: {error.Message}";
            }
        }

        if (!IsCurrent()) return;
        if (failed > 0)
            StatusText = $"Opened {opened} dropped {(opened == 1 ? "file" : "files")}; skipped {failed}. {firstError}";
        else if (opened > 1)
            StatusText = $"Opened {opened} dropped files.";

        bool IsCurrent() => workspace == Volatile.Read(ref _workspaceOpenRequest) && IsSameEditorIntent();

        bool IsSameEditorIntent() => CanOpenExternalDrop && !token.IsCancellationRequested &&
            intent == Volatile.Read(ref _sourceRunIntent) &&
            ReferenceEquals(SelectedDocument, selection) && SelectedDocument?.TextRevision == revision;
    }

    private async Task<WorkspaceDocumentText?> ReadDroppedTextAsync(string path, CancellationToken token)
    {
        var source = await _workspaceFileService.ReadDocumentTextWithinLimitAsync(path, DropCharacterLimit, token).ConfigureAwait(false);
        if (source is null)
            throw new IOException("The file exceeds the two-million-character drop limit. Use Open File to open larger text files.");
        if (source.Text.Any(character => char.IsControl(character) && character is not ('\r' or '\n' or '\t' or '\f')))
            throw new IOException("The file does not look like a text document.");
        return source;
    }
}
