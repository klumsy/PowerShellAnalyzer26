using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    private ExplorerTrashScope? _activeExplorerTrash;

    internal bool CanReviewExplorerTrash(FileExplorerItemViewModel item) =>
        _workspaceTrashService.IsSupported && CaptureExplorerRow(item) is not null;

    internal async Task<ExplorerTrashReview?> ReviewExplorerTrashAsync(FileExplorerItemViewModel item)
    {
        const string stale = "The Explorer item or an affected tab changed. Open a new Trash review.";
        var root = WorkspaceFolderPath;
        var workspaceRequest = Volatile.Read(ref _workspaceOpenRequest);
        var executionIntent = Interlocked.Read(ref _sourceRunIntent);
        var refresh = _explorerRefreshRevision;
        if (!_workspaceTrashService.IsSupported || CaptureExplorerRow(item) is not { } row ||
            GetMoveSegments(root, item.FullPath) is not { Length: > 0 } segments)
            return null;
        var scope = new ExplorerTrashScope(item.FullPath, item.IsDirectory);
        if (GetBlocker() is { } blocker)
        {
            StatusText = blocker;
            return null;
        }

        WorkspaceTrashTicket ticket;
        try { ticket = await _workspaceTrashService.InspectAsync(root, segments, item.IsDirectory); }
        catch (Exception error) when (IsWorkspaceFileError(error))
        {
            if (IsOriginCurrent()) StatusText = $"Could not review {item.Name}: {error.Message}";
            return null;
        }
        if (!IsOriginCurrent()) return null;

        var reviewedTabs = AffectedTabs();
        var visibleTabs = reviewedTabs.Select(tab => new ExplorerTrashReview.OpenTab(
            Path.GetRelativePath(root, tab.Document.SourcePath!), tab.Document.IsDirty ? "Unsaved edits" : "Open")).ToArray();
        return new(item.Name, row.RelativePath, item.IsDirectory, visibleTabs, ApplyAsync);

        async Task<string?> ApplyAsync()
        {
            if (!IsOriginCurrent() || !reviewedTabs.SequenceEqual(AffectedTabs())) return stale;
            if (GetBlocker() is { } reason) return reason;

            string? error = null;
            await RunDocumentFileOperationAsync(async () =>
            {
                _activeExplorerTrash = scope;
                var fallback = SelectionFallback();
                var selectionRevision = _fileExplorerSelectionRevision;
                if (_pendingExplorerFileOpen is { } pending && scope.Contains(pending.Item.FullPath))
                    _pendingExplorerFileOpen = null;
                try
                {
                    try { await _workspaceTrashService.MoveAsync(ticket); }
                    catch (Exception failure) when (IsWorkspaceFileError(failure))
                    {
                        error = $"Could not move {item.Name} to Trash. {failure.Message}";
                        return;
                    }

                    if (_isDisposing) return;
                    foreach (var tab in AffectedTabs())
                    {
                        tab.Document.KeepOpen();
                        tab.Document.DiskState = OpenDocumentDiskState.Missing;
                        if (_openDiskDocuments.TryGetValue(tab.Document, out var watcher)) QueueOpenDiskCheck(watcher);
                    }
                    if (_explorerTransfer is { } transfer && transfer.Sources.Any(source => scope.Contains(source.Item.FullPath)))
                        ClearExplorerTransfer();

                    if (workspaceRequest == Volatile.Read(ref _workspaceOpenRequest) && root == WorkspaceFolderPath)
                    {
                        RefreshFileExplorerCommand.Cancel();
                        ++_fileExplorerRevealRevision;
                        await RefreshFileExplorerAsync(CancellationToken.None);
                        if (selectionRevision == _fileExplorerSelectionRevision &&
                            (SelectedFileExplorerItem is null || scope.Contains(SelectedFileExplorerItem.FullPath)) && fallback is not null &&
                            EnumerateFileExplorerItems(FileExplorerItems).FirstOrDefault(candidate =>
                                !candidate.IsPlaceholder && PathsEqual(candidate.FullPath, fallback)) is { } surviving)
                            SetFileExplorerSelection(surviving);
                        StatusText = $"Moved {item.Name} to Trash." +
                            (reviewedTabs.Length > 0 ? " Open tabs were kept. Use Save As to keep editing at a new path." : "");
                    }
                }
                finally { _activeExplorerTrash = null; }
            });
            return error;
        }

        bool IsOriginCurrent() => row.IsCurrent() && refresh == _explorerRefreshRevision &&
            workspaceRequest == Volatile.Read(ref _workspaceOpenRequest) && root == WorkspaceFolderPath &&
            executionIntent == Interlocked.Read(ref _sourceRunIntent);

        string? GetBlocker()
        {
            if (_documentFileOperationInProgress || NewRunspaceCommand.IsRunning || ToggleBreakpointCommand.IsRunning)
                return "Finish the current file action before moving an item to Trash.";
            if (Runspaces.Any(runspace => runspace.IsBusy || runspace.IsDebuggerStopped) ||
                OwnedScriptDebugger is { CanReplace: false } debugger && scope.Contains(debugger.SourcePath))
                return "Stop the active script or debugger before moving this item to Trash.";
            return null;
        }

        TrashTabWitness[] AffectedTabs() => Documents.Where(document => document.SourcePath is { } path && scope.Contains(path))
            .Select(document => new TrashTabWitness(document, document.SourcePathRevision, document.TextRevision, document.IsDirty)).ToArray();

        string? SelectionFallback()
        {
            if (SelectedFileExplorerItem is not { } selected || !scope.Contains(selected.FullPath)) return null;
            if (FindSiblings(root, segments[..^1]) is not { } siblings) return null;
            var index = siblings.IndexOf(item);
            if (index < 0) return null;
            var neighbor = siblings.Skip(index + 1).FirstOrDefault(candidate => !candidate.IsPlaceholder) ??
                siblings.Take(index).LastOrDefault(candidate => !candidate.IsPlaceholder);
            return neighbor?.FullPath ?? (segments.Length > 1 ? Path.GetDirectoryName(item.FullPath) : null);
        }
    }

    private sealed record ExplorerTrashScope(string Path, bool IsDirectory)
    {
        internal bool Contains(string path) => PathsEqual(Path, path) || IsDirectory && GetMoveSegments(Path, path) is not null;
    }

    private sealed record TrashTabWitness(DocumentTabViewModel Document, long PathRevision, long TextRevision, bool IsDirty);
}

public sealed record ExplorerTrashReview(string Name, string RelativePath, bool IsDirectory,
    IReadOnlyList<ExplorerTrashReview.OpenTab> Tabs, Func<Task<string?>> Apply)
{
    public string Description => IsDirectory
        ? "Move this folder and its contents to the operating system's Trash."
        : "Move this file to the operating system's Trash.";
    public bool HasTabs => Tabs.Count > 0;
    public sealed record OpenTab(string Path, string State);
}
