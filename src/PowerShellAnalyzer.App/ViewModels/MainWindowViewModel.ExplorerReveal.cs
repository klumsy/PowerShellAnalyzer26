using Avalonia.Threading;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    private long _fileExplorerRevealRevision;
    private long _fileExplorerSelectionRevision;
    private long _explorerFollowRevision;
    private bool _followActiveFileInExplorer;

    internal event Action<FileExplorerItemViewModel, Func<bool>>? FileExplorerRevealRequested;

    public bool FollowActiveFileInExplorer
    {
        get => _followActiveFileInExplorer;
        set
        {
            if (SetProperty(ref _followActiveFileInExplorer, value))
            {
                InvalidatePendingExplorerFollow();
                QueueExplorerFollow();
            }
        }
    }

    internal void InvalidatePendingExplorerFollow() => _explorerFollowRevision++;

    private bool CanFollowActiveFile => !_isDisposing && FollowActiveFileInExplorer && IsFileExplorerVisible;

    private void QueueExplorerFollow()
    {
        if (_publishingExplorerBatch || _movingExplorerDrop || !CanFollowActiveFile || SelectedDocument?.SourcePath is not { } source ||
            !Path.IsPathFullyQualified(WorkspaceFolderPath) || GetWorkspaceFileSegments(WorkspaceFolderPath, source) is null)
        {
            return;
        }

        var revealRevision = _fileExplorerRevealRevision;
        var followRevision = _explorerFollowRevision;
        var selectionRevision = _fileExplorerSelectionRevision;
        var workspaceRequest = Volatile.Read(ref _workspaceOpenRequest);
        var workspace = WorkspaceFolderPath;
        // Finish the tab/tree transaction first (for example, Save As has not yet inserted the new row).
        Dispatcher.UIThread.Post(() =>
        {
            if (CanFollowActiveFile && revealRevision == _fileExplorerRevealRevision && followRevision == _explorerFollowRevision &&
                selectionRevision == _fileExplorerSelectionRevision && workspace == WorkspaceFolderPath &&
                workspaceRequest == Volatile.Read(ref _workspaceOpenRequest))
            {
                _ = RevealExplorerDocumentAsync(automatic: true);
            }
        }, DispatcherPriority.Background);
    }

    private long SetFileExplorerSelection(FileExplorerItemViewModel? item)
    {
        if (item is not null) item = GetShownExplorerSelection(item);
        if (ReferenceEquals(_selectedFileExplorerItem, item))
        {
            return _fileExplorerSelectionRevision;
        }

        var revision = ++_fileExplorerSelectionRevision;
        SetProperty(ref _selectedFileExplorerItem, item, nameof(SelectedFileExplorerItem));
        return revision;
    }

    private Task RevealActiveFileInExplorerAsync() => RevealExplorerDocumentAsync(automatic: false);

    private Task RevealExplorerDocumentAsync(bool automatic) =>
        RevealExplorerPathAsync(SelectedDocument?.SourcePath, automatic);

    private async Task<bool> RevealExplorerPathAsync(string? sourcePath, bool automatic,
        Func<bool>? stillRequested = null, Action<string>? reportFailure = null,
        CancellationToken cancellationToken = default, Func<Task<bool>>? validateFile = null, bool revealDirectory = false)
    {
        var revision = ++_fileExplorerRevealRevision;
        var followRevision = _explorerFollowRevision;
        var selectionRevision = _fileExplorerSelectionRevision;
        var workspaceRequest = Volatile.Read(ref _workspaceOpenRequest);
        var treeRevision = _workspaceTreeRevision;
        var workspacePath = WorkspaceFolderPath;
        if (!IsCurrent())
        {
            return false;
        }

        if (string.IsNullOrWhiteSpace(sourcePath))
        {
            return Fail("Save the untitled document before revealing it in Explorer.");
        }

        if (!Path.IsPathFullyQualified(workspacePath))
        {
            return Fail("Open a workspace folder before revealing the active file in Explorer.");
        }

        var segments = GetWorkspaceFileSegments(workspacePath, sourcePath);
        if (segments is null)
        {
            return Fail(revealDirectory ? "The runspace location is outside the current workspace." : "The file is outside the current workspace.");
        }

        var ancestors = new List<FileExplorerItemViewModel>();
        IEnumerable<FileExplorerItemViewModel> siblings = FileExplorerItems;
        var path = workspacePath;
        for (var index = 0; index < segments.Length; index++)
        {
            path = Path.Combine(path, segments[index]);
            var isDirectory = revealDirectory || index < segments.Length - 1;
            var item = siblings.FirstOrDefault(candidate => candidate.IsDirectory == isDirectory &&
                !candidate.IsPlaceholder && PathsEqual(candidate.FullPath, path));
            if (item is null)
            {
                return Fail($"Could not find {Path.GetFileName(sourcePath)} in Explorer. Refresh Explorer and try again.");
            }
            if (!ExplorerFilterShows(item)) return Fail(ExplorerEntryHiddenMessage);

            if (index == segments.Length - 1)
            {
                if (validateFile is not null && !await validateFile())
                {
                    return Fail("The file is no longer available in the workspace. Reopen Quick Open to rescan.");
                }
                if (!IsCurrent())
                {
                    return false;
                }

                // Resolve the whole path before changing disclosure, selection, or pane visibility.
                foreach (var ancestor in ancestors)
                {
                    ancestor.IsExpanded = true;
                    if (!IsCurrent())
                    {
                        return false;
                    }
                }

                if (!automatic)
                {
                    ShowDocumentMap = false;
                    IsFileExplorerVisible = true;
                }
                if (!IsCurrent())
                {
                    return false;
                }

                // Accept only this reveal's own selection change, not any later change during notification or layout.
                selectionRevision = SetFileExplorerSelection(item);
                if (!IsCurrent())
                {
                    return false;
                }
                if (!automatic) StatusText = $"Revealed {item.Name} in Explorer.";
                // A Quick Open dialog can close now; the view still needs its layout-time scroll.
                FileExplorerRevealRequested?.Invoke(item, IsPublished);
                return true;
            }

            await EnsureFileExplorerChildrenLoadedAsync(item);
            if (!IsCurrent())
            {
                return false;
            }

            if (item.LoadState == FileExplorerLoadState.Error)
            {
                return Fail($"Could not reveal the {(revealDirectory ? "folder" : "file")}: {item.Name}: {item.LoadErrorText}");
            }

            ancestors.Add(item);
            siblings = item.Children;
        }
        return false;

        bool IsPublished() => !_isDisposing && revision == _fileExplorerRevealRevision && selectionRevision == _fileExplorerSelectionRevision &&
            workspaceRequest == Volatile.Read(ref _workspaceOpenRequest) && workspacePath == WorkspaceFolderPath && treeRevision == _workspaceTreeRevision &&
            (!automatic || CanFollowActiveFile && followRevision == _explorerFollowRevision);

        bool IsCurrent() => IsPublished() && !cancellationToken.IsCancellationRequested && stillRequested?.Invoke() != false;

        bool Fail(string message)
        {
            if (IsCurrent() && !automatic)
            {
                if (reportFailure is null) StatusText = message;
                else reportFailure(message);
            }
            return false;
        }
    }

    internal string? GetRelativeExplorerPath(FileExplorerItemViewModel item) =>
        !item.IsPlaceholder && GetWorkspaceFileSegments(WorkspaceFolderPath, item.FullPath) is { } segments
            ? string.Join(Path.DirectorySeparatorChar, segments)
            : null;

    internal (string RelativePath, Func<bool> IsCurrent)? CaptureExplorerRow(FileExplorerItemViewModel item,
        bool requireExpandedAncestors = true, bool requireShown = true)
    {
        var root = WorkspaceFolderPath;
        var workspaceRequest = Volatile.Read(ref _workspaceOpenRequest);
        var treeRevision = _workspaceTreeRevision;
        var visibilityRevision = _explorerVisibilityRevision;
        if (item.IsPlaceholder || GetWorkspaceFileSegments(root, item.FullPath) is not { } segments || !IsCurrent())
        {
            return null;
        }

        return (string.Join(Path.DirectorySeparatorChar, segments), IsCurrent);

        bool IsCurrent()
        {
            if (_isDisposing || !IsFileExplorerVisible || root != WorkspaceFolderPath || treeRevision != _workspaceTreeRevision ||
                workspaceRequest != Volatile.Read(ref _workspaceOpenRequest) ||
                requireShown && (visibilityRevision != _explorerVisibilityRevision || !ExplorerFilterShows(item)))
            {
                return false;
            }

            IEnumerable<FileExplorerItemViewModel> siblings = FileExplorerItems;
            var path = root;
            for (var i = 0; i < segments.Length - 1; i++)
            {
                path = Path.Combine(path, segments[i]);
                var folder = siblings.FirstOrDefault(candidate => candidate.IsDirectory && !candidate.IsPlaceholder &&
                    PathsEqual(candidate.FullPath, path));
                if (folder is null || requireExpandedAncestors && !folder.IsExpanded || requireShown && !ExplorerFilterShows(folder))
                {
                    return false;
                }

                siblings = folder.Children;
            }

            return siblings.Contains(item);
        }
    }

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
