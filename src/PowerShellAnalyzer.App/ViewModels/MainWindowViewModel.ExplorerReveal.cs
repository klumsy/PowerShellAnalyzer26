namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    private long _fileExplorerRevealRevision;

    internal event Action<FileExplorerItemViewModel, Func<bool>>? FileExplorerRevealRequested;

    private async Task RevealActiveFileInExplorerAsync()
    {
        var revision = ++_fileExplorerRevealRevision;
        var workspaceRequest = Volatile.Read(ref _workspaceOpenRequest);
        var workspacePath = WorkspaceFolderPath;
        var sourcePath = SelectedDocument?.SourcePath;
        if (!IsCurrent())
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(sourcePath))
        {
            StatusText = "Save the untitled document before revealing it in Explorer.";
            return;
        }

        if (!Path.IsPathFullyQualified(workspacePath))
        {
            StatusText = "Open a workspace folder before revealing the active file in Explorer.";
            return;
        }

        var segments = GetWorkspaceFileSegments(workspacePath, sourcePath);
        if (segments is null)
        {
            StatusText = "The active file is outside the current workspace.";
            return;
        }

        var ancestors = new List<FileExplorerItemViewModel>();
        IEnumerable<FileExplorerItemViewModel> siblings = FileExplorerItems;
        var path = workspacePath;
        for (var index = 0; index < segments.Length; index++)
        {
            path = Path.Combine(path, segments[index]);
            var isDirectory = index < segments.Length - 1;
            var item = siblings.FirstOrDefault(candidate => candidate.IsDirectory == isDirectory &&
                !candidate.IsPlaceholder && PathsEqual(candidate.FullPath, path));
            if (item is null)
            {
                StatusText = $"Could not find {Path.GetFileName(sourcePath)} in Explorer. Refresh Explorer and try again.";
                return;
            }

            if (!isDirectory)
            {
                // Resolve the whole path before changing disclosure, selection, or pane visibility.
                foreach (var ancestor in ancestors)
                {
                    ancestor.IsExpanded = true;
                }

                IsFileExplorerVisible = true;
                SelectedFileExplorerItem = item;
                StatusText = $"Revealed {item.Name} in Explorer.";
                FileExplorerRevealRequested?.Invoke(item, IsCurrent);
                return;
            }

            await EnsureFileExplorerChildrenLoadedAsync(item);
            if (!IsCurrent())
            {
                return;
            }

            if (item.LoadState == FileExplorerLoadState.Error)
            {
                StatusText = $"Could not reveal the active file: {item.Name}: {item.LoadErrorText}";
                return;
            }

            ancestors.Add(item);
            siblings = item.Children;
        }

        bool IsCurrent() => !_isDisposing && revision == _fileExplorerRevealRevision &&
            workspaceRequest == Volatile.Read(ref _workspaceOpenRequest) && workspacePath == WorkspaceFolderPath;
    }

    internal string? GetRelativeExplorerPath(FileExplorerItemViewModel item) =>
        item is { IsPlaceholder: false } && GetWorkspaceFileSegments(WorkspaceFolderPath, item.FullPath) is { } segments
            ? string.Join(Path.DirectorySeparatorChar, segments)
            : null;

    private static string[]? GetWorkspaceFileSegments(string workspacePath, string filePath)
    {
        if (!Path.IsPathFullyQualified(workspacePath) || !Path.IsPathFullyQualified(filePath))
        {
            return null;
        }

        var relative = Path.GetRelativePath(workspacePath, filePath);
        if (Path.IsPathRooted(relative))
        {
            return null;
        }

        var segments = relative.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
            StringSplitOptions.RemoveEmptyEntries);
        return segments.Length == 0 || segments[0] is ".." or "." ? null : segments;
    }
}
