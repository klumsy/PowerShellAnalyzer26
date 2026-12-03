using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    private ExplorerTrashScope? _activeExplorerTrash;

    internal bool CanReviewExplorerTrash(FileExplorerItemViewModel item) =>
        _workspaceTrashService.IsSupported && CaptureExplorerRow(item) is not null;

    internal Task<ExplorerTrashReview?> ReviewExplorerTrashAsync(FileExplorerItemViewModel item) => ReviewExplorerTrashAsync([item]);

    internal async Task<ExplorerTrashReview?> ReviewExplorerTrashAsync(IReadOnlyList<FileExplorerItemViewModel> selected,
        Func<bool>? selectionIsCurrent = null)
    {
        const string stale = "The Explorer selection or an affected tab changed. Open a new Trash review.";
        if (!_workspaceTrashService.IsSupported || selected.Count == 0) return null;
        var root = WorkspaceFolderPath;
        var workspaceRequest = Volatile.Read(ref _workspaceOpenRequest);
        var executionIntent = Interlocked.Read(ref _sourceRunIntent);
        var refresh = _explorerRefreshRevision;
        var items = selected.DistinctBy(item => item.FullPath, ExplorerPathComparer).ToArray();
        var directories = items.Where(item => item.IsDirectory).Select(item => item.FullPath).ToHashSet(ExplorerPathComparer);
        var checks = new List<Func<bool>>(items.Length);
        var sources = new List<TrashSource>();
        foreach (var item in items)
        {
            if (CaptureExplorerRow(item) is not { } row || GetMoveSegments(root, item.FullPath) is not { Length: > 0 } segments)
                return null;
            checks.Add(row.IsCurrent);
            if (HasSelectedExplorerAncestor(root, item.FullPath, directories)) continue;
            if (sources.Count == ExplorerTransferLimit)
            {
                StatusText = $"Move up to {ExplorerTransferLimit} top-level Explorer items to Trash at a time.";
                return null;
            }
            sources.Add(new(new(item.FullPath, item.IsDirectory), segments, new(item.Name, row.RelativePath, item.IsDirectory)));
        }

        var scope = new ExplorerTrashScope(sources.Select(source => source.Path).ToArray());
        if (!IsOriginCurrent()) return null;
        if (GetBlocker(scope) is { } blocker)
        {
            StatusText = blocker;
            return null;
        }

        var plan = new List<(TrashSource Source, WorkspaceTrashTicket Ticket)>(sources.Count);
        foreach (var source in sources)
        {
            try
            {
                var ticket = await _workspaceTrashService.InspectAsync(root, source.Segments, source.Path.IsDirectory);
                if (!IsOriginCurrent()) return null;
                plan.Add((source, ticket));
            }
            catch (Exception error) when (IsWorkspaceFileError(error))
            {
                if (IsOriginCurrent()) StatusText = $"Could not review {source.Entry.RelativePath}: {error.Message}";
                return null;
            }
        }

        var reviewedTabs = AffectedTabs(scope);
        var visibleTabs = reviewedTabs.Select(tab => new ExplorerTrashReview.OpenTab(
            Path.GetRelativePath(root, tab.Document.SourcePath!), tab.Document.IsDirty ? "Unsaved edits" : "Open")).ToArray();
        var applied = false;
        return new(sources.Select(source => source.Entry).ToArray(), visibleTabs, ApplyAsync);

        async Task<string?> ApplyAsync(CancellationToken token)
        {
            if (applied) return "This Trash review was already used. Open a new review.";
            if (!ReviewIsCurrent()) return stale + " Nothing was moved.";
            applied = true;
            if (GetBlocker(scope) is { } reason) return reason;

            string? issue = null;
            var moved = new List<TrashPath>(plan.Count);
            await RunDocumentFileOperationAsync(async () =>
            {
                _activeExplorerTrash = scope;
                var selection = _fileExplorerSelectionRevision;
                var selectedPath = SelectedFileExplorerItem?.FullPath;
                var subject = string.Empty;
                try
                {
                    // Check the entire set before the first native move. Each native recycle also rechecks its own ticket.
                    foreach (var (source, ticket) in plan)
                    {
                        subject = source.Entry.RelativePath;
                        token.ThrowIfCancellationRequested();
                        if (!ReviewIsCurrent()) { issue = stale; return; }
                        await _workspaceTrashService.ValidateAsync(ticket, token);
                    }
                    foreach (var (source, ticket) in plan)
                    {
                        subject = source.Entry.RelativePath;
                        token.ThrowIfCancellationRequested();
                        if (!ReviewIsCurrent()) { issue = stale; break; }
                        if (GetBlocker(scope, applying: true) is { } blocked) { issue = blocked; break; }
                        if (_pendingExplorerFileOpen is { } pending && source.Path.Contains(pending.Item.FullPath))
                            _pendingExplorerFileOpen = null;
                        StatusText = $"Moving {moved.Count + 1} of {plan.Count} to Trash: {subject}";
                        await _workspaceTrashService.MoveAsync(ticket, token);
                        // Reconcile a successful native move even if Stop was requested while it was in flight.
                        moved.Add(source.Path);
                        if (_isDisposing) break;
                        foreach (var document in Documents.Where(tab => tab.SourcePath is { } path && source.Path.Contains(path)))
                        {
                            document.KeepOpen();
                            document.DiskState = OpenDocumentDiskState.Missing;
                            if (_openDiskDocuments.TryGetValue(document, out var watcher)) QueueOpenDiskCheck(watcher);
                        }
                    }
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { issue = "Move to Trash stopped."; }
                catch (Exception failure) when (IsWorkspaceFileError(failure))
                {
                    issue = $"Could not move {subject} to Trash. {failure.Message}";
                }
                finally
                {
                    try
                    {
                        if (!_isDisposing && moved.Count != 0)
                        {
                            var actual = new ExplorerTrashScope(moved.ToArray());
                            if (_explorerTransfer is { } transfer && transfer.Sources.Any(source => moved.Any(path =>
                                path.Contains(source.Item.FullPath) || source.Item.IsDirectory && GetMoveSegments(source.Item.FullPath, path.Path) is not null)))
                                ClearExplorerTransfer();

                            if (IsWorkspaceCurrent())
                            {
                                var fallback = selectedPath is not null && actual.Contains(selectedPath)
                                    ? TrashSelectionFallback(root, selectedPath, actual) : null;
                                RefreshFileExplorerCommand.Cancel();
                                ++_fileExplorerRevealRevision;
                                await RefreshFileExplorerAsync(CancellationToken.None);
                                if (selection == _fileExplorerSelectionRevision && fallback is not null &&
                                    (SelectedFileExplorerItem is null || actual.Contains(SelectedFileExplorerItem.FullPath)) &&
                                    EnumerateFileExplorerItems(FileExplorerItems).FirstOrDefault(candidate =>
                                        !candidate.IsPlaceholder && PathsEqual(candidate.FullPath, fallback)) is { } surviving)
                                    SetFileExplorerSelection(surviving);
                            }
                        }
                    }
                    finally { _activeExplorerTrash = null; }
                }
            });

            if (moved.Count == 0)
            {
                var failureMessage = (issue ?? "The Trash review is no longer available.") + " Nothing was moved.";
                if (IsWorkspaceCurrent()) StatusText = failureMessage;
                return failureMessage;
            }
            var summary = moved.Count == plan.Count
                ? plan.Count == 1 ? $"Moved {plan[0].Source.Entry.Name} to Trash." : $"Moved {moved.Count} items to Trash."
                : $"Moved {moved.Count} of {plan.Count} items to Trash. {issue} Remaining items were not moved.";
            if (reviewedTabs.Length > 0)
                summary += " Open tabs were kept. Use Save As for drafts whose files were moved.";
            if (!_isDisposing && IsWorkspaceCurrent()) StatusText = summary;
            return moved.Count == plan.Count ? null : summary;
        }

        bool IsWorkspaceCurrent() => !_isDisposing && workspaceRequest == Volatile.Read(ref _workspaceOpenRequest) && root == WorkspaceFolderPath;
        bool IsOriginCurrent() => IsWorkspaceCurrent() && refresh == _explorerRefreshRevision &&
            executionIntent == Interlocked.Read(ref _sourceRunIntent) && selectionIsCurrent?.Invoke() != false && checks.All(check => check());
        bool ReviewIsCurrent() => IsOriginCurrent() && reviewedTabs.SequenceEqual(AffectedTabs(scope));
    }

    private string? GetBlocker(ExplorerTrashScope scope, bool applying = false)
    {
        if (!applying && _documentFileOperationInProgress || NewRunspaceCommand.IsRunning || ToggleBreakpointCommand.IsRunning)
            return "Finish the current file action before moving items to Trash.";
        if (Runspaces.Any(runspace => runspace.IsBusy || runspace.IsDebuggerStopped) ||
            OwnedScriptDebugger is { CanReplace: false } debugger && scope.Contains(debugger.SourcePath))
            return "Stop the active script or debugger before moving items to Trash.";
        return null;
    }

    private TrashTabWitness[] AffectedTabs(ExplorerTrashScope scope) => Documents
        .Where(document => document.SourcePath is { } path && scope.Contains(path))
        .Select(document => new TrashTabWitness(document, document.SourcePathRevision, document.TextRevision, document.IsDirty)).ToArray();

    private string? TrashSelectionFallback(string root, string selectedPath, ExplorerTrashScope moved)
    {
        for (var path = selectedPath; GetMoveSegments(root, path) is { Length: > 0 } segments; path = Path.GetDirectoryName(path)!)
        {
            if (!moved.Contains(path)) return path;
            if (FindSiblings(root, segments[..^1]) is not { } siblings) continue;
            var index = siblings.ToList().FindIndex(row => PathsEqual(row.FullPath, path));
            if (index < 0) continue;
            bool Survives(FileExplorerItemViewModel row) => !row.IsPlaceholder && !moved.Contains(row.FullPath);
            var neighbor = siblings.Skip(index + 1).FirstOrDefault(Survives) ?? siblings.Take(index).LastOrDefault(Survives);
            if (neighbor is not null) return neighbor.FullPath;
        }
        return null;
    }

    private sealed record ExplorerTrashScope(TrashPath[] Paths)
    {
        internal bool Contains(string path) => Paths.Any(entry => entry.Contains(path));
    }

    private sealed record TrashPath(string Path, bool IsDirectory)
    {
        internal bool Contains(string path) => PathsEqual(Path, path) || IsDirectory && GetMoveSegments(Path, path) is not null;
    }

    private sealed record TrashSource(TrashPath Path, string[] Segments, ExplorerTrashReview.ReviewedEntry Entry);
    private sealed record TrashTabWitness(DocumentTabViewModel Document, long PathRevision, long TextRevision, bool IsDirty);
}

public sealed record ExplorerTrashReview(IReadOnlyList<ExplorerTrashReview.ReviewedEntry> Entries,
    IReadOnlyList<ExplorerTrashReview.OpenTab> Tabs, Func<CancellationToken, Task<string?>> Apply)
{
    public bool IsBatch => Entries.Count > 1;
    public string Name => Entries[0].Name;
    public string RelativePath => Entries[0].RelativePath;
    public bool IsDirectory => Entries[0].IsDirectory;
    public string Title => IsBatch ? $"Move {Entries.Count} items to Trash?" : "Move to Trash?";
    public string Description => IsBatch ? "Move the reviewed files and folders to the operating system's Trash."
        : IsDirectory ? "Move this folder and its contents to the operating system's Trash."
        : "Move this file to the operating system's Trash.";
    public bool HasTabs => Tabs.Count > 0;
    public sealed record ReviewedEntry(string Name, string RelativePath, bool IsDirectory)
    {
        public string Kind => IsDirectory ? "Folder" : "File";
    }
    public sealed record OpenTab(string Path, string State);
}
