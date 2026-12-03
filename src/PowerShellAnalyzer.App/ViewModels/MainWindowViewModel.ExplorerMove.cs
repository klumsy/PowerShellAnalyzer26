namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    private ExplorerRelocation? _activeExplorerRelocation;

    internal ExplorerMoveTarget? CaptureExplorerMove(
        FileExplorerItemViewModel item, bool staged = false, bool dragging = false)
    {
        const string stale = "The Explorer item changed. Reopen Move to Folder from the current row.";
        var root = WorkspaceFolderPath;
        var workspaceRequest = Volatile.Read(ref _workspaceOpenRequest);
        var listingRevision = _explorerRefreshRevision;
        var revealRevision = _fileExplorerRevealRevision;
        var selectionRevision = _fileExplorerSelectionRevision;
        var source = item.FullPath;
        if (CaptureExplorerRow(item, requireExpandedAncestors: !staged, requireShown: !staged) is not { } row ||
            GetMoveSegments(root, source) is not { Length: > 0 } segments)
        {
            return null;
        }

        return new(root, IsCurrent, CanMoveTo, MoveAsync);

        bool IsCurrent() => row.IsCurrent() && (!dragging ||
            listingRevision == _explorerRefreshRevision && revealRevision == _fileExplorerRevealRevision);

        bool CanMoveTo(string folder) => IsCurrent() && GetMoveSegments(root, folder) is { } destinationParent &&
            IsDifferentParent(folder, destinationParent);

        bool IsDifferentParent(string folder, string[] destinationParent) =>
            !segments[..^1].SequenceEqual(destinationParent, ExplorerPathComparer) &&
            (!item.IsDirectory || GetMoveSegments(source, folder) is null);

        async Task<string?> MoveAsync(string folder)
        {
            if (!IsCurrent())
            {
                return stale;
            }
            if (GetMoveSegments(root, folder) is not { } destinationParent)
            {
                return "Choose a destination folder inside this workspace.";
            }
            if (!IsDifferentParent(folder, destinationParent))
            {
                return "Choose a different folder that is not inside the item being moved.";
            }
            if (_documentFileOperationInProgress || NewRunspaceCommand.IsRunning || ToggleBreakpointCommand.IsRunning)
            {
                return "Finish the current file action before moving this item.";
            }

            var destination = Path.Combine(root, Path.Combine([.. destinationParent, segments[^1]]));
            var relocation = new ExplorerRelocation(source, destination, item.IsDirectory, destinationParent,
                staged ? _fileExplorerSelectionRevision : selectionRevision);
            if (Runspaces.Any(runspace => runspace.IsBusy || runspace.IsDebuggerStopped) ||
                OwnedScriptDebugger is { CanReplace: false } debugger && relocation.Contains(debugger.SourcePath))
            {
                return "Stop the active script or debugger before moving this item.";
            }
            if (Documents.Any(document => document.SourcePath is { } path &&
                (string.Equals(path, destination, StringComparison.OrdinalIgnoreCase) ||
                    item.IsDirectory && GetMoveSegments(destination, path) is not null)))
            {
                return "A document at the destination is already open.";
            }

            string? error = null;
            await RunDocumentFileOperationAsync(async () =>
            {
                var breakpointPlans = BeginExplorerRelocation(relocation);
                if (_pendingExplorerFileOpen is { } pending && relocation.Contains(pending.Item.FullPath))
                {
                    _pendingExplorerFileOpen = null;
                }
                try
                {
                    try
                    {
                        await _workspaceFileService.MoveWorkspaceEntryAsync(root, segments[..^1], destinationParent, segments[^1], item.IsDirectory);
                    }
                    catch (Exception failure) when (IsWorkspaceFileError(failure) || failure is EntryPointNotFoundException)
                    {
                        error = $"Could not move {item.Name}: {failure.Message}";
                        return;
                    }

                    var breakpointNote = await CompleteExplorerRelocationAsync(relocation, breakpointPlans);
                    if (!_isDisposing && workspaceRequest == Volatile.Read(ref _workspaceOpenRequest) && root == WorkspaceFolderPath)
                    {
                        RefreshFileExplorerCommand.Cancel();
                        _fileExplorerRevealRevision++;
                        await RefreshFileExplorerAsync(CancellationToken.None, relocation with { BreakpointNote = breakpointNote.Message });
                    }
                }
                finally
                {
                    EndExplorerRelocation(breakpointPlans);
                }
            });
            return error;
        }
    }

    internal readonly record struct ExplorerMoveTarget(string Root, Func<bool> IsCurrent, Func<string, bool> CanMoveTo,
        Func<string, Task<string?>> Apply);

    private static string[]? GetMoveSegments(string root, string path)
    {
        if (!Path.IsPathFullyQualified(path))
        {
            return null;
        }

        try
        {
            path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        }
        catch (Exception error) when (IsWorkspaceFileError(error))
        {
            return null;
        }
        if (ExplorerPathComparer.Equals(Path.TrimEndingDirectorySeparator(root), path))
        {
            return [];
        }

        return GetWorkspaceFileSegments(root, path) is { Length: > 0 } segments &&
            ExplorerPathComparer.Equals(Path.Combine(root, Path.Combine(segments)), path) ? segments : null;
    }

    private sealed record ExplorerRelocation(string From, string To, bool IsDirectory, string[] DestinationParent, long SelectionRevision)
    {
        internal bool Contains(string path) => PathsEqual(From, path) || IsDirectory && GetMoveSegments(From, path) is not null;
        internal bool Touches(string path) => Contains(path) || PathsEqual(To, path) ||
            IsDirectory && GetMoveSegments(To, path) is not null;

        internal string BreakpointNote { get; init; } = "";

        internal string Map(string path) => PathsEqual(From, path) ? To :
            IsDirectory && GetMoveSegments(From, path) is { Length: > 0 } segments ? Path.Combine(To, Path.Combine(segments)) : path;
    }
}
