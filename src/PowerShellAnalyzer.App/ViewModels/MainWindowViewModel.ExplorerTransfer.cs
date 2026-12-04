using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    internal const int ExplorerTransferLimit = 24;
    private ExplorerTransfer? _explorerTransfer;
    private CancellationTokenSource? _explorerTransferCancellation;
    private bool _movingExplorerDrop;

    public bool HasExplorerTransfer => _explorerTransfer is not null;
    public bool HasExplorerCut => _explorerTransfer?.IsCut == true;
    public string ExplorerTransferLabel => HasExplorerCut ? "CUT" : "COPY";
    public string ExplorerTransferName => _explorerTransfer is { } transfer
        ? transfer.Sources is [var single] ? single.Item.Name : $"{transfer.Sources.Length} items" : "";
    public string ExplorerTransferHint => _explorerTransfer is { } transfer
        ? string.Join(Environment.NewLine, transfer.Sources.Select(source => source.Item.FullPath)) : "";
    internal bool IsExplorerTransferRunning => _explorerTransferCancellation is not null;

    internal bool StageExplorerTransfer(FileExplorerItemViewModel item, bool cut)
    {
        if (_documentFileOperationInProgress || CaptureExplorerTransferSource(item) is not { } source)
            return false;
        var move = cut ? CaptureExplorerMove(item, staged: true)?.Apply : null;
        if (cut && move is null)
            return false;

        SetExplorerTransfer(new(WorkspaceFolderPath, [source], cut, move));
        StatusText = cut ? $"Cut {item.Name}. Paste into a workspace folder to move it." :
            $"Copied {item.Name} for pasting saved bytes inside this workspace.";
        return true;
    }

    internal bool StageExplorerTransferSelection(IReadOnlyList<FileExplorerItemViewModel> selected, bool cut = false)
    {
        if (CaptureExplorerTransferSelection(selected, cut, cut ? "Cut" : "Copy") is not { } transfer) return false;
        SetExplorerTransfer(transfer);
        var count = $"{transfer.Sources.Length} {(transfer.Sources.Length == 1 ? "item" : "items")}";
        StatusText = cut ? $"Cut {count}. Paste into a workspace folder to move {(transfer.Sources.Length == 1 ? "it" : "them")}."
            : $"Copied {count} for pasting saved bytes inside this workspace.";
        return true;
    }

    private ExplorerTransfer? CaptureExplorerTransferSelection(IReadOnlyList<FileExplorerItemViewModel> selected, bool cut, string verb)
    {
        if (_documentFileOperationInProgress || selected.Count == 0) return null;
        var items = selected.DistinctBy(item => item.FullPath, ExplorerPathComparer).ToArray();
        var directories = items.Where(item => item.IsDirectory).Select(item => item.FullPath).ToHashSet(ExplorerPathComparer);
        var sources = new List<ExplorerTransferSource>();
        foreach (var item in items)
        {
            if (CaptureExplorerTransferSource(item) is not { } source) return null;
            if (HasSelectedExplorerAncestor(WorkspaceFolderPath, item.FullPath, directories)) continue;
            if (sources.Count == ExplorerTransferLimit)
            {
                StatusText = $"{verb} up to {ExplorerTransferLimit} top-level Explorer items at a time.";
                return null;
            }
            sources.Add(source);
        }
        return new(WorkspaceFolderPath, sources.ToArray(), cut);
    }

    private static bool HasSelectedExplorerAncestor(string root, string path, IReadOnlySet<string> directories)
    {
        for (var parent = Path.GetDirectoryName(path); parent is not null && !ExplorerPathComparer.Equals(parent, root);
            parent = Path.GetDirectoryName(parent))
            if (directories.Contains(parent)) return true;
        return false;
    }

    private ExplorerTransferSource? CaptureExplorerTransferSource(FileExplorerItemViewModel item) =>
        CaptureExplorerRow(item) is not null &&
        CaptureExplorerRow(item, requireExpandedAncestors: false, requireShown: false) is { } source &&
        GetMoveSegments(WorkspaceFolderPath, item.FullPath) is { Length: > 0 } parts
            ? new(item, parts, source.IsCurrent) : null;

    internal void ClearExplorerTransfer()
    {
        RequestExplorerTransferCancellation();
        SetExplorerTransfer(null);
    }

    internal void CancelExplorerTransferFromKeyboard()
    {
        if (_movingExplorerDrop) RequestExplorerTransferCancellation();
        else ClearExplorerTransfer();
    }

    private void RequestExplorerTransferCancellation()
    {
        if (_explorerTransferCancellation is { IsCancellationRequested: false } pending)
        {
            pending.Cancel();
            if (!_isDisposing) StatusText = _movingExplorerDrop || HasExplorerCut ? "Move cancellation requested." : "Copy cancellation requested.";
        }
    }

    private void SetExplorerTransfer(ExplorerTransfer? transfer)
    {
        if (ReferenceEquals(_explorerTransfer, transfer))
            return;
        _explorerTransfer = transfer;
        OnPropertyChanged(nameof(HasExplorerTransfer));
        OnPropertyChanged(nameof(HasExplorerCut));
        OnPropertyChanged(nameof(ExplorerTransferLabel));
        OnPropertyChanged(nameof(ExplorerTransferName));
        OnPropertyChanged(nameof(ExplorerTransferHint));
    }

    internal Func<Task>? CaptureExplorerPaste(FileExplorerItemViewModel? destination, Func<bool>? mayRevealCopy = null)
    {
        if (_explorerTransfer is not { } transfer || !IsFileExplorerVisible || transfer.Root != WorkspaceFolderPath)
            return null;
        var row = destination is null ? null : CaptureExplorerRow(destination);
        var workspaceRequest = Volatile.Read(ref _workspaceOpenRequest);
        if (destination is not null && row is null)
            return null;
        var folder = destination is null ? transfer.Root : destination.IsDirectory ? destination.FullPath :
            Path.GetDirectoryName(destination.FullPath);
        if (folder is null || GetMoveSegments(transfer.Root, folder) is not { } parent)
            return null;

        return PasteAsync;

        async Task PasteAsync()
        {
            if (!DestinationIsCurrent() || !ReferenceEquals(_explorerTransfer, transfer))
                return;
            if (!transfer.Sources.All(source => source.IsCurrent()))
            {
                ClearExplorerTransfer();
                StatusText = transfer.Sources.Length == 1 ? "The staged Explorer item changed. Select it and cut or copy again." :
                    "The staged Explorer selection changed. Select the items and cut or copy again.";
                return;
            }
            if (_documentFileOperationInProgress)
            {
                StatusText = "Finish the current file action before pasting.";
                return;
            }

            var error = transfer.SingleMove is { } move ? await move(folder)
                : transfer.IsCut ? await MoveExplorerBatchAsync(transfer, folder, parent,
                    () => ReferenceEquals(_explorerTransfer, transfer) && DestinationIsCurrent(), mayRevealCopy)
                : transfer.Sources is [var source]
                ? await CopyExplorerEntryAsync(transfer, source, parent, mayRevealCopy)
                : await CopyExplorerBatchAsync(transfer, folder, parent, DestinationIsCurrent, mayRevealCopy);
            if (_isDisposing || transfer.Root != WorkspaceFolderPath || !ReferenceEquals(_explorerTransfer, transfer))
                return;
            if (error is not null)
                StatusText = error;
            else if (transfer.IsCut)
                ClearExplorerTransfer();
        }

        bool DestinationIsCurrent() => !_isDisposing && IsFileExplorerVisible && transfer.Root == WorkspaceFolderPath &&
            workspaceRequest == Volatile.Read(ref _workspaceOpenRequest) && (row is null || row.Value.IsCurrent());
    }

    private async Task<string?> CopyExplorerEntryAsync(ExplorerTransfer transfer, ExplorerTransferSource source, string[] parent,
        Func<bool>? mayRevealCopy)
    {
        var directory = source.Item.IsDirectory;
        var name = GetExplorerCopyName(source, parent);
        if (!WorkspaceEntryName.IsPortable(name))
            return directory ? "This folder name cannot be pasted. Rename it to a portable name first." :
                "This filename cannot be pasted. Use Duplicate File to choose a portable name.";

        var destination = Path.Combine(transfer.Root, Path.Combine([.. parent, name]));
        if (Documents.Any(document => PathsEqual(document.SourcePath, destination)))
            return "A document with that path is already open.";
        var selection = _fileExplorerSelectionRevision;
        var request = Volatile.Read(ref _workspaceOpenRequest);
        string? error = null;
        using var cancellation = new CancellationTokenSource();
        _explorerTransferCancellation = cancellation;
        try
        {
            StatusText = $"Copying {source.Item.Name}...";
            await RunDocumentFileOperationAsync(async () =>
            {
                try
                {
                    await CopyExplorerSourceAsync(transfer.Root, source, parent, name, cancellation.Token);
                }
                catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { return; }
                catch (Exception failure) when (IsWorkspaceFileError(failure) || failure is EntryPointNotFoundException)
                {
                    error = $"Could not paste {source.Item.Name}: {failure.Message}";
                    return;
                }
                if (!_isDisposing && request == Volatile.Read(ref _workspaceOpenRequest) && transfer.Root == WorkspaceFolderPath)
                {
                    var folderName = parent.Length == 0 ? "workspace root" : Path.Combine(parent);
                    RefreshFileExplorerCommand.Cancel();
                    await RefreshFileExplorerAsync(CancellationToken.None, null, copy:
                        new(destination, directory, parent, selection, $"Copied {name} to {folderName}.",
                            () => !cancellation.IsCancellationRequested && mayRevealCopy?.Invoke() != false));
                }
            });
        }
        finally
        {
            if (ReferenceEquals(_explorerTransferCancellation, cancellation)) _explorerTransferCancellation = null;
        }
        return error;
    }

    private static string GetExplorerCopyName(ExplorerTransferSource source, string[] parent) =>
        source.SourceParts[..^1].SequenceEqual(parent, ExplorerPathComparer)
            ? source.Item.IsDirectory ? source.Item.Name + " copy" : SuggestExplorerCopyName(source.Item.Name) : source.Item.Name;

    private Task CopyExplorerSourceAsync(string root, ExplorerTransferSource source, string[] parent, string name, CancellationToken token) =>
        source.Item.IsDirectory
            ? _workspaceFileService.CopyWorkspaceDirectoryAsync(root, source.SourceParts[..^1], parent, source.SourceParts[^1], name, token)
            : _workspaceFileService.CopyWorkspaceFileAsync(root, source.SourceParts[..^1], parent, source.SourceParts[^1], name, token);

    private sealed record ExplorerTransfer(string Root, ExplorerTransferSource[] Sources, bool IsCut,
        Func<string, Task<string?>>? SingleMove = null);
    private sealed record ExplorerTransferSource(FileExplorerItemViewModel Item, string[] SourceParts, Func<bool> IsCurrent);

    private sealed record ExplorerCopyReveal(string Path, bool IsDirectory, string[] DestinationParent, long SelectionRevision,
        string Status, Func<bool>? MayReveal = null);
}
