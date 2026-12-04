using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    private static readonly StringComparer ExplorerPathComparer = OperatingSystem.IsWindows()
        ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
    private long _workspaceTreeRevision;
    private long _explorerRefreshRevision;

    private bool CanRefreshFileExplorer() => !_isDisposing && Path.IsPathFullyQualified(WorkspaceFolderPath);

    private Task RefreshFileExplorerAsync(CancellationToken cancellationToken) => RefreshFileExplorerAsync(cancellationToken, null);

    private async Task RefreshFileExplorerAsync(CancellationToken cancellationToken, ExplorerRelocation? move,
        ExplorerAutomaticRefresh? automatic = null, ExplorerCopyReveal? copy = null, ExplorerMoveBatchReveal? batch = null)
    {
        if (!CanRefreshFileExplorer())
        {
            return;
        }

        var root = WorkspaceFolderPath;
        var workspaceRequest = Volatile.Read(ref _workspaceOpenRequest);
        var treeRevision = _workspaceTreeRevision;
        var refreshRevision = ++_explorerRefreshRevision;
        var moves = batch?.Moves ?? (move is null ? [] : [move]);
        var firstMove = moves.FirstOrDefault();
        var knownDirectories = automatic?.Directories ?? EnumerateFileExplorerItems(FileExplorerItems)
            .Where(item => item.IsDirectory && (item.IsExpanded || item.ChildrenLoaded ||
                item.LoadState is FileExplorerLoadState.Loading or FileExplorerLoadState.Error))
            .Select(item => Map(item.FullPath)).ToHashSet(ExplorerPathComparer);
        if ((firstMove?.DestinationParent ?? copy?.DestinationParent) is { } destinationParent)
        {
            var directory = root;
            foreach (var part in destinationParent)
            {
                directory = Path.Combine(directory, part);
                knownDirectories.Add(directory);
            }
        }

        try
        {
            var snapshot = await Task.Run(() => ReadExplorerSnapshotAsync(root, knownDirectories, cancellationToken), cancellationToken)
                .ConfigureAwait(false);
            await _uiDispatcher.InvokeAsync(() =>
            {
                if (!IsCurrent())
                {
                    return;
                }

                var selection = SelectedFileExplorerItem;
                var selectedMove = selection is null ? null : moves.FirstOrDefault(entry => entry.Contains(selection.FullPath));
                var revealMove = firstMove is not null && IsFileExplorerVisible && _fileExplorerSelectionRevision == firstMove.SelectionRevision &&
                    batch?.MayReveal() != false;
                var revealCopy = copy is not null && IsFileExplorerVisible && _fileExplorerSelectionRevision == copy.SelectionRevision &&
                    copy.MayReveal?.Invoke() != false;
                var useDestination = revealMove && selectedMove is null;
                var targetPath = revealCopy ? copy!.Path : useDestination ? firstMove!.To :
                    selection is null ? null : selectedMove?.Map(selection.FullPath) ?? selection.FullPath;
                var targetIsDirectory = revealCopy ? copy!.IsDirectory : useDestination ? firstMove!.IsDirectory : selection?.IsDirectory;
                var expanded = firstMove is null ? null : EnumerateFileExplorerItems(FileExplorerItems)
                    .Where(item => item.IsDirectory && item.IsExpanded && moves.Any(entry => entry.Contains(item.FullPath)))
                    .Select(item => Map(item.FullPath)).ToHashSet(ExplorerPathComparer);
                // A reveal still resolving old row references must not select a removed row.
                var revealRevision = ++_fileExplorerRevealRevision;
                ReconcileExplorerDirectory(_explorerRootItems, snapshot.Listings[root], snapshot.Listings);
                if (expanded is not null)
                {
                    foreach (var item in EnumerateFileExplorerItems(FileExplorerItems).Where(item => item.IsDirectory && expanded.Contains(item.FullPath)))
                    {
                        item.IsExpanded = true;
                    }
                }
                if (targetPath is not null)
                {
                    var target = EnumerateFileExplorerItems(FileExplorerItems).FirstOrDefault(item =>
                        !item.IsPlaceholder && item.IsDirectory == targetIsDirectory &&
                        ExplorerPathComparer.Equals(item.FullPath, targetPath));
                    if ((revealMove || revealCopy) && target is not null && GetMoveSegments(root, target.FullPath) is { Length: > 0 } segments)
                    {
                        var directory = root;
                        var siblings = FileExplorerItems;
                        foreach (var part in segments[..^1])
                        {
                            directory = Path.Combine(directory, part);
                            if (siblings.FirstOrDefault(item => item.IsDirectory && PathsEqual(item.FullPath, directory)) is not { } parent)
                            {
                                break;
                            }
                            parent.IsExpanded = true;
                            siblings = parent.Children;
                        }
                        var revision = SetFileExplorerSelection(target);
                        FileExplorerRevealRequested?.Invoke(target, () => IsCurrent() && IsFileExplorerVisible &&
                            revealRevision == _fileExplorerRevealRevision && revision == _fileExplorerSelectionRevision &&
                            ReferenceEquals(SelectedFileExplorerItem, target) && CaptureExplorerRow(target) is not null);
                    }
                    else if (selection is not null)
                    {
                        SelectedFileExplorerItem = target;
                    }
                }

                var refreshed = snapshot.Errors.Count switch
                {
                    0 => "Refreshed Explorer.",
                    1 => $"Refreshed Explorer, but one folder could not be read. {snapshot.Errors[0]}",
                    _ => $"Refreshed Explorer, but {snapshot.Errors.Count} folders could not be read. {snapshot.Errors[0]}"
                };
                if (automatic is null)
                {
                    var fileAction = GetFileAction();
                    StatusText = fileAction is null ? refreshed : fileAction + (snapshot.Errors.Count == 0 ? string.Empty : $" {refreshed}");
                }
                SyncExplorerWatches();
                if (automatic is null && ExplorerGitEnabled) _ = RefreshExplorerGitAsync();
            });
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception error) when (IsExplorerListingError(error))
        {
            await _uiDispatcher.InvokeAsync(() =>
            {
                if (automatic is null && IsCurrent())
                {
                    var fileAction = GetFileAction();
                    StatusText = (fileAction is null ? "" : fileAction + " ") + $"Could not refresh Explorer: {error.Message}";
                }
            });
        }

        bool IsCurrent() => !_isDisposing && !cancellationToken.IsCancellationRequested && root == WorkspaceFolderPath &&
            treeRevision == _workspaceTreeRevision && workspaceRequest == Volatile.Read(ref _workspaceOpenRequest) &&
            (automatic is null || refreshRevision == _explorerRefreshRevision && automatic.IsCurrent());

        string Map(string path) => moves.FirstOrDefault(entry => entry.Contains(path))?.Map(path) ?? path;

        string? GetFileAction() => batch?.Status ?? (move is null ? copy?.Status : MovedStatus(move));

        string MovedStatus(ExplorerRelocation relocation) => $"Moved {Path.GetFileName(relocation.From)} to " +
            $"{(relocation.DestinationParent.Length == 0 ? "workspace root" : Path.GetRelativePath(root, Path.GetDirectoryName(relocation.To)!))}." +
            relocation.BreakpointNote;
    }

    private async Task<ExplorerSnapshot> ReadExplorerSnapshotAsync(string root, HashSet<string> knownDirectories,
        CancellationToken cancellationToken, long? restoreForRequest = null)
    {
        var listings = new Dictionary<string, IReadOnlyList<WorkspaceFileEntry>>(ExplorerPathComparer);
        var errors = new List<string>();
        var pending = new Queue<string>();
        var restoreRowBudget = 4096;
        pending.Enqueue(root);
        while (pending.TryDequeue(out var directory))
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var isRestoredBranch = restoreForRequest is not null && !ExplorerPathComparer.Equals(root, directory);
                if (isRestoredBranch && (restoreRowBudget == 0 || restoreForRequest != Volatile.Read(ref _workspaceOpenRequest))) break;
                var entries = isRestoredBranch
                    ? await _workspaceFileService.ReadExplorerRestoreEntriesAsync(root, directory, restoreRowBudget, cancellationToken).ConfigureAwait(false)
                    : await _workspaceFileService.GetEntriesAsync(directory, cancellationToken).ConfigureAwait(false);
                if (entries is null || isRestoredBranch && entries.Count > restoreRowBudget) continue;
                if (isRestoredBranch) restoreRowBudget -= entries.Count;
                listings.Add(directory, entries);
                foreach (var entry in entries)
                {
                    // Follow only directories still present in the refreshed parent list.
                    if (entry.IsDirectory && knownDirectories.Remove(entry.FullPath))
                    {
                        pending.Enqueue(entry.FullPath);
                    }
                }
            }
            catch (Exception error) when (directory != root && IsExplorerListingError(error))
            {
                errors.Add($"{directory}: {error.Message}");
            }
        }
        return new ExplorerSnapshot(listings, errors);
    }

    private void ReconcileExplorerDirectory(ExplorerDirectoryItems siblings,
        IReadOnlyList<WorkspaceFileEntry> entries, Dictionary<string, IReadOnlyList<WorkspaceFileEntry>> listings)
    {
        var byPath = siblings.Where(item => !item.IsPlaceholder)
            .ToLookup(item => item.FullPath, ExplorerPathComparer);
        var desired = entries.Select(entry =>
        {
            var existing = byPath[entry.FullPath].FirstOrDefault(item => item.IsDirectory == entry.IsDirectory);
            return (Entry: entry, Item: existing ?? CreateFileExplorerItem(entry), IsNew: existing is null);
        }).ToArray();
        var retained = desired.Select(row => row.Item).ToHashSet();
        for (var index = siblings.Count - 1; index >= 0; index--)
        {
            if (!retained.Contains(siblings[index]))
            {
                siblings.RemoveAt(index);
            }
        }

        for (var index = 0; index < entries.Count; index++)
        {
            var (entry, item, isNew) = desired[index];
            if (isNew)
            {
                siblings.Insert(index, item);
            }
            else if (!ReferenceEquals(item, siblings[index]))
            {
                siblings.Move(siblings.IndexOf(item), index);
            }
            if (!isNew) siblings.UpdateHiddenAttribute(item, entry.HiddenAttribute);

            if (!item.IsDirectory)
            {
                continue;
            }

            if (listings.TryGetValue(item.FullPath, out var children))
            {
                ReconcileExplorerChildren(item, children, listings);
            }
            else if (!item.ChildrenLoaded && (item.LoadState is FileExplorerLoadState.NotLoaded or FileExplorerLoadState.Empty)
                     && item.HasChildren != entry.HasChildren)
            {
                // Unvisited directories get a fresh disclosure hint, not a complete listing.
                item.HasChildren = entry.HasChildren;
                item.LoadState = item.HasChildren ? FileExplorerLoadState.NotLoaded : FileExplorerLoadState.Empty;
                if (item.HasChildren)
                {
                    item.Children.Add(FileExplorerItemViewModel.CreatePlaceholder(FileExplorerItemViewModel.LoadingLabel));
                }
                else
                {
                    item.Children.Clear();
                }
            }
        }
    }

    private void ReconcileExplorerChildren(FileExplorerItemViewModel item, IReadOnlyList<WorkspaceFileEntry> children,
        Dictionary<string, IReadOnlyList<WorkspaceFileEntry>> listings)
    {
        item.ChildrenLoadRevision++;
        item.ChildrenLoadTask = null;
        ReconcileExplorerDirectory(item.DirectoryItems, children, listings);
        item.ChildrenLoaded = true;
        item.HasChildren = children.Count > 0;
        item.LoadState = item.HasChildren ? FileExplorerLoadState.Loaded : FileExplorerLoadState.Empty;
        item.LoadErrorText = null;
    }

    private static bool IsExplorerListingError(Exception error) => error is IOException or UnauthorizedAccessException or ArgumentException;

    private sealed record ExplorerSnapshot(Dictionary<string, IReadOnlyList<WorkspaceFileEntry>> Listings, List<string> Errors);
}
