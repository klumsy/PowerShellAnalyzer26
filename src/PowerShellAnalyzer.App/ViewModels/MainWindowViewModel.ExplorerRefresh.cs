using System.Collections.ObjectModel;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    private static readonly StringComparer ExplorerPathComparer = OperatingSystem.IsWindows()
        ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
    private long _workspaceTreeRevision;

    private bool CanRefreshFileExplorer() => !_isDisposing && Path.IsPathFullyQualified(WorkspaceFolderPath);

    private async Task RefreshFileExplorerAsync(CancellationToken cancellationToken)
    {
        if (!CanRefreshFileExplorer())
        {
            return;
        }

        var root = WorkspaceFolderPath;
        var workspaceRequest = Volatile.Read(ref _workspaceOpenRequest);
        var treeRevision = _workspaceTreeRevision;
        var knownDirectories = EnumerateFileExplorerItems(FileExplorerItems)
            .Where(item => item.IsDirectory && (item.IsExpanded || item.ChildrenLoaded ||
                item.LoadState is FileExplorerLoadState.Loading or FileExplorerLoadState.Error))
            .Select(item => item.FullPath).ToHashSet(ExplorerPathComparer);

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
                // A reveal still resolving old row references must not select a removed row.
                _fileExplorerRevealRevision++;
                ReconcileExplorerDirectory(FileExplorerItems, snapshot.Listings[root], snapshot.Listings);
                if (selection is not null)
                {
                    SelectedFileExplorerItem = EnumerateFileExplorerItems(FileExplorerItems).FirstOrDefault(item =>
                        !item.IsPlaceholder && item.IsDirectory == selection.IsDirectory &&
                        ExplorerPathComparer.Equals(item.FullPath, selection.FullPath));
                }

                StatusText = snapshot.Errors.Count switch
                {
                    0 => "Refreshed Explorer.",
                    1 => $"Refreshed Explorer, but one folder could not be read. {snapshot.Errors[0]}",
                    _ => $"Refreshed Explorer, but {snapshot.Errors.Count} folders could not be read. {snapshot.Errors[0]}"
                };
            });
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception error) when (IsExplorerListingError(error))
        {
            await _uiDispatcher.InvokeAsync(() =>
            {
                if (IsCurrent())
                {
                    StatusText = $"Could not refresh Explorer: {error.Message}";
                }
            });
        }

        bool IsCurrent() => !_isDisposing && !cancellationToken.IsCancellationRequested && root == WorkspaceFolderPath &&
            treeRevision == _workspaceTreeRevision && workspaceRequest == Volatile.Read(ref _workspaceOpenRequest);
    }

    private async Task<ExplorerSnapshot> ReadExplorerSnapshotAsync(string root, HashSet<string> knownDirectories,
        CancellationToken cancellationToken)
    {
        var listings = new Dictionary<string, IReadOnlyList<WorkspaceFileEntry>>(ExplorerPathComparer);
        var errors = new List<string>();
        var pending = new Queue<string>();
        pending.Enqueue(root);
        while (pending.TryDequeue(out var directory))
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var entries = await _workspaceFileService.GetEntriesAsync(directory, cancellationToken).ConfigureAwait(false);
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

    private void ReconcileExplorerDirectory(ObservableCollection<FileExplorerItemViewModel> siblings,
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

            if (!item.IsDirectory)
            {
                continue;
            }

            if (listings.TryGetValue(item.FullPath, out var children))
            {
                item.ChildrenLoadRevision++;
                item.ChildrenLoadTask = null;
                ReconcileExplorerDirectory(item.Children, children, listings);
                item.ChildrenLoaded = true;
                item.HasChildren = children.Count > 0;
                item.LoadState = item.HasChildren ? FileExplorerLoadState.Loaded : FileExplorerLoadState.Empty;
                item.LoadErrorText = null;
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

    private static bool IsExplorerListingError(Exception error) => error is IOException or UnauthorizedAccessException or ArgumentException;

    private sealed record ExplorerSnapshot(Dictionary<string, IReadOnlyList<WorkspaceFileEntry>> Listings, List<string> Errors);
}
