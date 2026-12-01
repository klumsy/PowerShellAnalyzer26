using System.Collections.ObjectModel;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    internal Func<string?, Task<string?>>? CaptureExplorerRename(FileExplorerItemViewModel item)
    {
        var root = WorkspaceFolderPath;
        var request = Volatile.Read(ref _workspaceOpenRequest);
        var source = item.FullPath;
        if (CaptureExplorerRow(item) is not { } row || GetWorkspaceFileSegments(root, source) is not { Length: > 0 } segments)
        {
            return null;
        }
        var parentSegments = segments[..^1];

        return async name =>
        {
            if (!row.IsCurrent())
            {
                return "The Explorer item changed. Reopen Rename from the current row.";
            }
            if (!WorkspaceEntryName.IsPortable(name))
            {
                return item.IsDirectory ? "Enter one portable folder name, not a path." :
                    "Enter one portable filename, not a path. Include the file extension if you want to keep it.";
            }
            if (item.Name == name)
            {
                return null;
            }
            if (_documentFileOperationInProgress)
            {
                return "Finish the current document file action before renaming.";
            }
            if (Runspaces.Any(runspace => runspace.IsBusy || runspace.IsDebuggerStopped) ||
                OwnedScriptDebugger is { CanReplace: false } debugger && IsMovedPath(debugger.SourcePath))
            {
                return "Stop the active script or debugger before renaming this item.";
            }

            var destination = Path.Combine(Path.GetDirectoryName(source)!, name!);
            if (Documents.Any(document => string.Equals(document.SourcePath, destination, StringComparison.OrdinalIgnoreCase) ||
                item.IsDirectory && document.SourcePath is { } open && GetWorkspaceFileSegments(destination, open) is not null))
            {
                return "A document at the destination is already open.";
            }

            string? error = null;
            await RunDocumentFileOperationAsync(async () =>
            {
                var selectionRevision = _fileExplorerSelectionRevision;
                try
                {
                    await _workspaceFileService.RenameWorkspaceEntryAsync(root, parentSegments, segments[^1], name!, item.IsDirectory);
                }
                catch (Exception failure) when (IsWorkspaceFileError(failure) || failure is EntryPointNotFoundException)
                {
                    error = $"Could not rename {item.Name}: {failure.Message}";
                    return;
                }

                // Open documents still need the new path even if Explorer has switched workspaces.
                foreach (var document in Documents.ToArray())
                {
                    if (document.SourcePath is { } path && IsMovedPath(path))
                    {
                        var replacement = PathsEqual(source, path) ? destination :
                            Path.Combine(destination, Path.GetRelativePath(source, path));
                        document.SourcePath = replacement;
                        document.Title = Path.GetFileName(replacement);
                    }
                }

                if (!_isDisposing && request == Volatile.Read(ref _workspaceOpenRequest) && root == WorkspaceFolderPath)
                {
                    RefreshFileExplorerCommand.Cancel();
                    _fileExplorerRevealRevision++;
                    if (FindSiblings(root, parentSegments) is { } siblings && siblings.Contains(item))
                    {
                        ApplyExplorerRename(siblings, item, destination, selectionRevision == _fileExplorerSelectionRevision);
                    }
                    else
                    {
                        await RefreshFileExplorerAsync(CancellationToken.None);
                    }

                    if (request == Volatile.Read(ref _workspaceOpenRequest) && root == WorkspaceFolderPath)
                    {
                        var hasBreakpoints = Runspaces.Any(runspace =>
                            runspace.Breakpoints.Any(breakpoint => breakpoint.Path is { } path && IsMovedPath(path)));
                        StatusText = $"Renamed {item.Name} to {name}." +
                            (hasBreakpoints ? " Breakpoints remain at their original paths." : string.Empty);
                    }
                }
            });
            return error;
        };

        bool IsMovedPath(string path) => PathsEqual(source, path) ||
            item.IsDirectory && GetWorkspaceFileSegments(source, path) is not null;
    }

    private ObservableCollection<FileExplorerItemViewModel>? FindSiblings(string root, string[] parentSegments)
    {
        var siblings = FileExplorerItems;
        foreach (var part in parentSegments)
        {
            root = Path.Combine(root, part);
            if (siblings.FirstOrDefault(row => row.IsDirectory && PathsEqual(root, row.FullPath)) is not { } parent)
            {
                return null;
            }
            siblings = parent.Children;
        }
        return siblings;
    }

    private void ApplyExplorerRename(ObservableCollection<FileExplorerItemViewModel> siblings, FileExplorerItemViewModel entry,
        string destination, bool selectionUnchanged)
    {
        var selection = SelectedFileExplorerItem;
        FileExplorerItemViewModel? movedSelection = null;
        var replacement = Clone(entry, destination);
        siblings.Remove(entry);
        var position = 0;
        while (position < siblings.Count && (siblings[position].IsDirectory != replacement.IsDirectory
                   ? siblings[position].IsDirectory : CompareExplorerNames(siblings[position].Name, replacement.Name) < 0))
        {
            position++;
        }
        siblings.Insert(position, replacement);

        if (movedSelection is not null || selectionUnchanged)
        {
            var target = movedSelection ?? replacement;
            var selected = SetFileExplorerSelection(target);
            FileExplorerRevealRequested?.Invoke(target, () => !_isDisposing && IsFileExplorerVisible &&
                selected == _fileExplorerSelectionRevision && ReferenceEquals(SelectedFileExplorerItem, target) &&
                CaptureExplorerRow(target) is not null);
        }

        FileExplorerItemViewModel Clone(FileExplorerItemViewModel old, string path)
        {
            var clone = CreateFileExplorerItem(new WorkspaceFileEntry(Path.GetFileName(path), path, old.IsDirectory, old.HasChildren));
            if (ReferenceEquals(old, selection))
            {
                movedSelection = clone;
            }
            if (old.ChildrenLoaded)
            {
                clone.Children.Clear();
                foreach (var child in old.Children.Where(child => !child.IsPlaceholder))
                {
                    clone.Children.Add(Clone(child, Path.Combine(path, child.Name)));
                }
                clone.ChildrenLoaded = true;
                clone.LoadState = old.LoadState;
            }
            clone.IsExpanded = old.IsExpanded;
            return clone;
        }
    }
}
