namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    internal ExplorerMoveTarget? CaptureExplorerDragMove(IReadOnlyList<FileExplorerItemViewModel> items,
        Func<bool> selectionIsCurrent, Func<bool> mayReveal)
    {
        if (CaptureExplorerTransferSelection(items, cut: true, verb: "Move") is not { } transfer) return null;
        var listing = _explorerRefreshRevision;
        var reveal = _fileExplorerRevealRevision;
        var workspaceRequest = Volatile.Read(ref _workspaceOpenRequest);
        return new(transfer.Root, IsCurrent, CanMoveTo, ApplyAsync);

        bool IsCurrent() => IsSelectionCurrent() && reveal == _fileExplorerRevealRevision;

        bool IsSelectionCurrent() => selectionIsCurrent() && listing == _explorerRefreshRevision &&
            transfer.Sources.All(source => source.IsCurrent());

        bool CanMoveTo(string folder) => IsCurrent() && GetMoveSegments(transfer.Root, folder) is { } parent &&
            transfer.Sources.All(source => !source.SourceParts[..^1].SequenceEqual(parent, ExplorerPathComparer) &&
                (!source.Item.IsDirectory || GetMoveSegments(source.Item.FullPath, folder) is null));

        async Task<string?> ApplyAsync(string folder)
        {
            if (_documentFileOperationInProgress || !CanMoveTo(folder) || GetMoveSegments(transfer.Root, folder) is not { } parent)
                return "The Explorer selection or destination changed. Nothing was moved.";

            Func<bool>? destinationIsCurrent = null;
            if (parent.Length != 0)
            {
                var destination = EnumerateFileExplorerItems(FileExplorerItems).FirstOrDefault(item =>
                    item.IsDirectory && ExplorerPathComparer.Equals(item.FullPath, folder));
                if (destination is null || CaptureExplorerRow(destination) is not { } row)
                    return "The Explorer destination changed. Nothing was moved.";
                destinationIsCurrent = row.IsCurrent;
            }

            // Relocating a selected draft changes the reveal revision itself. The drop is
            // already confirmed; retain the source selection, listing and destination proofs.
            var error = await MoveExplorerBatchAsync(transfer, folder, parent, () => IsSelectionCurrent() &&
                destinationIsCurrent?.Invoke() != false, mayReveal, directDrop: true);
            return workspaceRequest == Volatile.Read(ref _workspaceOpenRequest) ? error : null;
        }
    }

    private async Task<string?> MoveExplorerBatchAsync(ExplorerTransfer transfer, string folder, string[] destinationParent,
        Func<bool> isAuthorized, Func<bool>? mayReveal, bool directDrop = false)
    {
        var outputNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var selection = _fileExplorerSelectionRevision;
        var workspaceRequest = Volatile.Read(ref _workspaceOpenRequest);
        var plan = new List<(ExplorerTransferSource Source, ExplorerRelocation Relocation)>();
        foreach (var source in transfer.Sources)
        {
            var name = source.SourceParts[^1];
            if (!outputNames.Add(name))
                return $"More than one selected item would be named {name}. Move them separately.";
            if (source.SourceParts[..^1].SequenceEqual(destinationParent, ExplorerPathComparer))
                return $"{name} is already in the destination. Choose a different folder for the selection.";
            if (source.Item.IsDirectory && GetMoveSegments(source.Item.FullPath, folder) is not null)
                return $"Choose a destination outside {name}.";
            plan.Add((source, new(source.Item.FullPath, Path.Combine(folder, name), source.Item.IsDirectory, destinationParent, selection)));
        }

        if (BlockingMove(plan.Select(entry => entry.Relocation)) is { } blocked) return blocked;

        var moved = new List<ExplorerRelocation>();
        var breakpoints = new ExplorerRelocationSummary();
        string? issue = null;
        using var cancellation = new CancellationTokenSource();
        _explorerTransferCancellation = cancellation;
        _movingExplorerDrop = directDrop;
        try
        {
            StatusText = $"Checking {plan.Count} items and their destination...";
            await RunDocumentFileOperationAsync(async () =>
            {
                try
                {
                    var entries = await _workspaceFileService.GetEntriesAsync(folder, cancellation.Token);
                    cancellation.Token.ThrowIfCancellationRequested();
                    if (!CanContinue() || plan.Any(entry => !entry.Source.IsCurrent()))
                    {
                        issue = "The selection or destination changed. Nothing was moved.";
                        return;
                    }
                    if (entries.FirstOrDefault(entry => outputNames.Contains(entry.Name)) is { } conflict)
                    {
                        issue = $"{conflict.Name} already exists in the destination. Nothing was moved.";
                        return;
                    }
                    foreach (var parent in plan.GroupBy(entry => Path.GetDirectoryName(entry.Source.Item.FullPath)!, ExplorerPathComparer))
                    {
                        var siblings = await _workspaceFileService.GetEntriesAsync(parent.Key, cancellation.Token);
                        cancellation.Token.ThrowIfCancellationRequested();
                        if (!CanContinue() || parent.Any(entry => !entry.Source.IsCurrent()))
                        {
                            issue = "The selection or destination changed. Nothing was moved.";
                            return;
                        }
                        var present = siblings.ToLookup(entry => entry.FullPath, ExplorerPathComparer);
                        foreach (var (source, _) in parent)
                        {
                            if (!present[source.Item.FullPath].Any(entry => entry.IsDirectory == source.Item.IsDirectory))
                            {
                                issue = $"{source.Item.Name} is missing or has changed type. Nothing was moved.";
                                return;
                            }
                        }
                    }
                    if (BlockingMove(plan.Select(entry => entry.Relocation)) is { } newBlock)
                    {
                        issue = newBlock;
                        return;
                    }

                    foreach (var (source, relocation) in plan)
                    {
                        cancellation.Token.ThrowIfCancellationRequested();
                        if (!CanContinue() || !source.IsCurrent())
                        {
                            issue = "The selection or destination changed.";
                            break;
                        }
                        if (BlockingMove([relocation]) is { } blockedEntry)
                        {
                            issue = blockedEntry;
                            break;
                        }
                        StatusText = $"Moving {moved.Count + 1} of {plan.Count}: {source.Item.Name}...";
                        var breakpointPlans = BeginExplorerRelocation(relocation);
                        if (_pendingExplorerFileOpen is { } pending && relocation.Contains(pending.Item.FullPath))
                            _pendingExplorerFileOpen = null;
                        try
                        {
                            try
                            {
                                await _workspaceFileService.MoveWorkspaceEntryAsync(transfer.Root, source.SourceParts[..^1], destinationParent,
                                    source.SourceParts[^1], source.Item.IsDirectory, cancellation.Token);
                            }
                            catch (Exception error) when (IsWorkspaceFileError(error) || error is EntryPointNotFoundException)
                            {
                                issue = $"Could not move {source.Item.Name}: {error.Message}";
                                break;
                            }

                            // Commit the logical relocation even if cancellation happened while the native rename finished.
                            moved.Add(relocation);
                            breakpoints += await CompleteExplorerRelocationAsync(relocation, breakpointPlans);
                        }
                        finally
                        {
                            EndExplorerRelocation(breakpointPlans);
                        }
                    }
                }
                catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
                catch (Exception error) when (IsWorkspaceFileError(error))
                {
                    issue = $"Could not inspect the move: {error.Message}";
                }

                if (!WorkspaceIsCurrent()) return;
                if (moved.Count == 0)
                {
                    if (cancellation.IsCancellationRequested) StatusText = "Move canceled. Nothing was moved.";
                    return;
                }
                var complete = moved.Count == plan.Count;
                var destination = destinationParent.Length == 0 ? "workspace root" : Path.Combine(destinationParent);
                var status = complete ? $"Moved {moved.Count} {(moved.Count == 1 ? "item" : "items")} to {destination}." :
                    $"Moved {moved.Count} of {plan.Count} items. " +
                    (cancellation.IsCancellationRequested ? "Move canceled. Completed moves were kept." : issue);
                RefreshFileExplorerCommand.Cancel();
                await RefreshFileExplorerAsync(CancellationToken.None, null, batch: new(moved.ToArray(), status + breakpoints.Message,
                    () => complete && !cancellation.IsCancellationRequested && mayReveal?.Invoke() != false));
            });
        }
        finally
        {
            if (ReferenceEquals(_explorerTransferCancellation, cancellation))
            {
                _explorerTransferCancellation = null;
                _movingExplorerDrop = false;
            }
        }
        return moved.Count == 0 && !cancellation.IsCancellationRequested ? issue : null;

        bool WorkspaceIsCurrent() => !_isDisposing && WorkspaceFolderPath == transfer.Root &&
            workspaceRequest == Volatile.Read(ref _workspaceOpenRequest);
        bool CanContinue() => !cancellation.IsCancellationRequested && WorkspaceIsCurrent() && isAuthorized();
    }

    private string? BlockingMove(IEnumerable<ExplorerRelocation> moves)
    {
        if (NewRunspaceCommand.IsRunning || ToggleBreakpointCommand.IsRunning)
            return "Finish the current runspace or breakpoint action before moving the selected items.";
        if (Runspaces.Any(runspace => runspace.IsBusy || runspace.IsDebuggerStopped))
            return "Stop the active script or debugger before moving the selected items.";
        foreach (var move in moves)
        {
            if (OwnedScriptDebugger is { CanReplace: false } debugger && move.Touches(debugger.SourcePath))
                return "Stop the private debugger before moving the selected items.";
            if (Documents.Any(document => document.SourcePath is { } path &&
                (string.Equals(path, move.To, StringComparison.OrdinalIgnoreCase) ||
                    move.IsDirectory && GetMoveSegments(move.To, path) is not null)))
                return "A document at the destination is already open. Close it before moving the selected items.";
        }
        return null;
    }

    private sealed record ExplorerMoveBatchReveal(ExplorerRelocation[] Moves, string Status, Func<bool> MayReveal);
}
