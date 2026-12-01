using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public partial class MainWindowViewModel
{
    internal Func<string?, Task<string?>>? CaptureNewExplorerEntry(FileExplorerItemViewModel folder, bool isDirectory)
    {
        var root = WorkspaceFolderPath;
        return GetWorkspaceFileSegments(root, folder.FullPath) is { } segments
            ? CaptureExplorerCreation(root, segments, folder, isDirectory)
            : null;
    }

    internal (string Path, Func<string?, Task<string?>> Create)? CaptureNewExplorerRootEntry(bool isDirectory)
    {
        var root = WorkspaceFolderPath;
        return Path.IsPathFullyQualified(root) && CaptureExplorerCreation(root, [], folder: null, isDirectory) is { } create
            ? (root, create)
            : null;
    }

    private Func<string?, Task<string?>>? CaptureExplorerCreation(string root, string[] segments, FileExplorerItemViewModel? folder,
        bool isDirectory)
    {
        var request = Volatile.Read(ref _workspaceOpenRequest);
        if (!IsCurrent())
        {
            return null;
        }

        var destination = segments.Length == 0 ? root : Path.Combine(root, Path.Combine(segments));
        return async input =>
        {
            var stale = $"The Explorer folder changed. Reopen {(isDirectory ? "New Folder" : "New Script")} from the current folder.";
            if (!IsCurrent())
            {
                return stale;
            }
            var name = isDirectory ? (WorkspaceEntryName.IsPortable(input) ? input : null) : GetNewScriptFileName(input);
            if (name is null)
            {
                return isDirectory
                    ? "Enter a portable folder name using letters, numbers, spaces, dots, hyphens or underscores."
                    : "Enter a portable filename using letters, numbers, spaces, dots, hyphens or underscores. A .ps1 extension is added if needed.";
            }

            var path = Path.Combine(destination, name);
            if (isDirectory)
            {
                return await CreateExplorerDirectoryAsync(root, segments, folder, name, path, IsCurrent);
            }

            try
            {
                await Task.Run(() => CheckNewScriptFolder(root, segments));
                if (!IsCurrent())
                {
                    return stale;
                }
                // Treat case-only filename aliases as conflicts even on case-sensitive volumes.
                if (Documents.Any(document => PathsEqual(document.SourcePath, path) ||
                    string.Equals(document.SourcePath, path, StringComparison.OrdinalIgnoreCase)))
                {
                    return "A document with that path is already open.";
                }

                var admitted = await Task.Run(async () =>
                {
                    // Recheck the path as close to exclusive create as possible, off the UI thread.
                    CheckNewScriptFolder(root, segments);
                    if (!IsCurrentWorkspace())
                    {
                        return false;
                    }

                    await _workspaceFileService.CreateNewTextAsync(path, string.Empty).ConfigureAwait(false);
                    return true;
                });
                if (!admitted)
                {
                    return stale;
                }
            }
            catch (Exception error) when (IsWorkspaceFileError(error))
            {
                return $"Could not create {name}: {error.Message}";
            }

            if (IsCurrent())
            {
                AddSavedFileToExplorer(path);
                bool opened;
                try
                {
                    opened = await OpenDocumentFromPathAsync(path, CancellationToken.None, IsCurrent);
                }
                catch (Exception error) when (IsWorkspaceFileError(error))
                {
                    if (IsCurrent())
                    {
                        StatusText = $"Created {name}, but could not open it: {error.Message}";
                    }
                    return null;
                }

                if (opened && IsCurrent() && PathsEqual(SelectedDocument?.SourcePath, path))
                {
                    await RevealActiveFileInExplorerAsync();
                }
            }
            return null;
        };

        bool IsCurrentWorkspace() => !_isDisposing && request == Volatile.Read(ref _workspaceOpenRequest) &&
            root == Volatile.Read(ref _workspaceFolderPath);

        bool IsCurrent()
        {
            if (!IsCurrentWorkspace())
            {
                return false;
            }
            if (folder is null)
            {
                return segments.Length == 0;
            }
            if (!folder.IsDirectory || folder.IsPlaceholder)
            {
                return false;
            }

            IEnumerable<FileExplorerItemViewModel> siblings = FileExplorerItems;
            var path = root;
            FileExplorerItemViewModel? current = null;
            foreach (var part in segments)
            {
                path = Path.Combine(path, part);
                current = siblings.FirstOrDefault(item => item.IsDirectory && !item.IsPlaceholder && PathsEqual(item.FullPath, path));
                if (current is null)
                {
                    return false;
                }
                siblings = current.Children;
            }
            return ReferenceEquals(current, folder);
        }
    }

    private async Task<string?> CreateExplorerDirectoryAsync(string root, string[] segments, FileExplorerItemViewModel? parent,
        string name, string path, Func<bool> isCurrent)
    {
        var selection = _fileExplorerSelectionRevision;
        var reveal = ++_fileExplorerRevealRevision;
        try
        {
            await _workspaceFileService.CreateNewDirectoryAsync(root, segments, name);
        }
        catch (Exception error) when (IsWorkspaceFileError(error))
        {
            return $"Could not create {name}: {error.Message}";
        }

        if (!isCurrent())
        {
            return null;
        }

        // A pending root refresh may have taken its snapshot before the folder existed.
        RefreshFileExplorerCommand.Cancel();
        if (parent is not null)
        {
            await EnsureFileExplorerChildrenLoadedAsync(parent);
            if (!isCurrent())
            {
                return null;
            }
            if (parent.LoadState == FileExplorerLoadState.Error)
            {
                StatusText = $"Created {name}, but could not list {parent.Name}: {parent.LoadErrorText}";
                return null;
            }
        }

        var siblings = parent?.Children ?? FileExplorerItems;
        var created = siblings.FirstOrDefault(item => item.IsDirectory && PathsEqual(item.FullPath, path));
        if (created is null)
        {
            created = CreateFileExplorerItem(new WorkspaceFileEntry(name, path, IsDirectory: true, HasChildren: false));
            var position = 0;
            while (position < siblings.Count && siblings[position].IsDirectory && CompareExplorerNames(siblings[position].Name, name) < 0)
            {
                position++;
            }
            siblings.Insert(position, created);
        }
        if (parent is not null)
        {
            parent.ChildrenLoaded = true;
            parent.HasChildren = true;
            parent.LoadState = FileExplorerLoadState.Loaded;
        }

        if (CanReveal())
        {
            parent?.IsExpanded = true;
            if (CanReveal())
            {
                selection = SetFileExplorerSelection(created);
                if (CanReveal())
                {
                    StatusText = $"Created folder {name}.";
                    FileExplorerRevealRequested?.Invoke(created, CanReveal);
                }
            }
        }

        return null;

        bool CanReveal() => isCurrent() && IsFileExplorerVisible && reveal == _fileExplorerRevealRevision &&
            selection == _fileExplorerSelectionRevision;
    }

    private static int CompareExplorerNames(string first, string second)
    {
        var comparison = StringComparer.OrdinalIgnoreCase.Compare(first, second);
        return comparison != 0 ? comparison : StringComparer.Ordinal.Compare(first, second);
    }

    private static string? GetNewScriptFileName(string? input)
    {
        if (input is null || !WorkspaceEntryName.IsPortable(input) || input[0] == '.')
        {
            return null;
        }

        var name = input.EndsWith(".ps1", StringComparison.OrdinalIgnoreCase) ? input : input + ".ps1";
        return name.Length <= 255 ? name : null;
    }

    private static void CheckNewScriptFolder(string root, string[] parts)
    {
        // Like Quick Open, reject the root itself and each known reparse point below it.
        // Portable path checks are not atomic with create; they do not protect against concurrent parent replacement.
        var path = Path.TrimEndingDirectorySeparator(root);
        RequireUnlinkedDirectory(path);
        foreach (var part in parts)
        {
            path = Path.Combine(path, part);
            RequireUnlinkedDirectory(path);
        }

        static void RequireUnlinkedDirectory(string path)
        {
            var attributes = File.GetAttributes(path);
            if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != FileAttributes.Directory)
            {
                throw new IOException("New Script requires an existing, unlinked workspace folder.");
            }
        }
    }
}
