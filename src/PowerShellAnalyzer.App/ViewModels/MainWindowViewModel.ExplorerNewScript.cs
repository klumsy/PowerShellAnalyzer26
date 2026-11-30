namespace PowerShellAnalyzer.App.ViewModels;

public partial class MainWindowViewModel
{
    internal Func<string?, Task<string?>>? CaptureNewExplorerScript(FileExplorerItemViewModel folder)
    {
        var root = WorkspaceFolderPath;
        return GetWorkspaceFileSegments(root, folder.FullPath) is { } segments
            ? CaptureExplorerScriptCreation(root, segments, folder)
            : null;
    }

    internal (string Path, Func<string?, Task<string?>> Create)? CaptureNewExplorerRootScript()
    {
        var root = WorkspaceFolderPath;
        return Path.IsPathFullyQualified(root) && CaptureExplorerScriptCreation(root, [], folder: null) is { } create
            ? (root, create)
            : null;
    }

    private Func<string?, Task<string?>>? CaptureExplorerScriptCreation(string root, string[] segments, FileExplorerItemViewModel? folder)
    {
        var request = Volatile.Read(ref _workspaceOpenRequest);
        if (!IsCurrent())
        {
            return null;
        }

        var destination = segments.Length == 0 ? root : Path.Combine(root, Path.Combine(segments));
        return async input =>
        {
            const string stale = "The Explorer folder changed. Reopen New Script from the current folder.";
            if (!IsCurrent())
            {
                return stale;
            }
            if (GetNewScriptFileName(input) is not { } name)
            {
                return "Enter a portable filename using letters, numbers, spaces, dots, hyphens or underscores. A .ps1 extension is added if needed.";
            }

            var path = Path.Combine(destination, name);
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

    private static string? GetNewScriptFileName(string? input)
    {
        if (string.IsNullOrEmpty(input) || input.Length > 255 || input[0] is ' ' or '.' || input[^1] is ' ' or '.' ||
            input.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not (' ' or '.' or '_' or '-')))
        {
            return null;
        }

        var stem = input.Split('.', 2)[0].TrimEnd().ToUpperInvariant();
        if (stem is "CON" or "PRN" or "AUX" or "NUL" ||
            (stem.Length == 4 && (stem.StartsWith("COM", StringComparison.Ordinal) || stem.StartsWith("LPT", StringComparison.Ordinal)) &&
                char.IsAsciiDigit(stem[3])))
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
