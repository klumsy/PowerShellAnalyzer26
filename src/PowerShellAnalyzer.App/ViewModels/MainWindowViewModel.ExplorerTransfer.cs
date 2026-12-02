using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    private ExplorerTransfer? _explorerTransfer;
    private CancellationTokenSource? _explorerCopyCancellation;

    public bool HasExplorerTransfer => _explorerTransfer is not null;
    public string ExplorerTransferLabel => _explorerTransfer is { Move: not null } ? "CUT" : "COPY";
    public string ExplorerTransferName => _explorerTransfer?.Item.Name ?? "";
    public string ExplorerTransferHint => _explorerTransfer?.Item.FullPath ?? "";

    internal bool StageExplorerTransfer(FileExplorerItemViewModel item, bool cut)
    {
        if (_documentFileOperationInProgress || CaptureExplorerRow(item) is null)
            return false;
        if (CaptureExplorerRow(item, requireExpandedAncestors: false) is not { } source ||
            GetMoveSegments(WorkspaceFolderPath, item.FullPath) is not { Length: > 0 } sourceParts)
            return false;
        var move = cut ? CaptureExplorerMove(item, staged: true)?.Apply : null;
        if (cut && move is null)
            return false;

        SetExplorerTransfer(new(item, WorkspaceFolderPath, sourceParts, source.IsCurrent, move));
        StatusText = cut ? $"Cut {item.Name}. Paste into a workspace folder to move it." :
            $"Copied {item.Name} for pasting saved bytes inside this workspace.";
        return true;
    }

    internal void ClearExplorerTransfer()
    {
        if (_explorerCopyCancellation is { IsCancellationRequested: false } copying)
        {
            copying.Cancel();
            if (!_isDisposing) StatusText = "Copy cancellation requested.";
        }
        SetExplorerTransfer(null);
    }

    private void SetExplorerTransfer(ExplorerTransfer? transfer)
    {
        if (ReferenceEquals(_explorerTransfer, transfer))
            return;
        _explorerTransfer = transfer;
        OnPropertyChanged(nameof(HasExplorerTransfer));
        OnPropertyChanged(nameof(ExplorerTransferLabel));
        OnPropertyChanged(nameof(ExplorerTransferName));
        OnPropertyChanged(nameof(ExplorerTransferHint));
    }

    internal Func<Task>? CaptureExplorerPaste(FileExplorerItemViewModel? destination)
    {
        if (_explorerTransfer is not { } transfer || !IsFileExplorerVisible || transfer.Root != WorkspaceFolderPath)
            return null;
        var row = destination is null ? null : CaptureExplorerRow(destination);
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
            if (!transfer.SourceIsCurrent())
            {
                ClearExplorerTransfer();
                StatusText = "The staged Explorer item changed. Select it and cut or copy again.";
                return;
            }
            if (_documentFileOperationInProgress)
            {
                StatusText = "Finish the current file action before pasting.";
                return;
            }

            var error = transfer.Move is { } move ? await move(folder) : await CopyExplorerEntryAsync(transfer, parent);
            if (_isDisposing || transfer.Root != WorkspaceFolderPath || !ReferenceEquals(_explorerTransfer, transfer))
                return;
            if (error is not null)
                StatusText = error;
            else if (transfer.Move is not null)
                ClearExplorerTransfer();
        }

        bool DestinationIsCurrent() => !_isDisposing && IsFileExplorerVisible && transfer.Root == WorkspaceFolderPath &&
            (row is null || row.Value.IsCurrent());
    }

    private async Task<string?> CopyExplorerEntryAsync(ExplorerTransfer transfer, string[] parent)
    {
        var sourceParent = transfer.SourceParts[..^1];
        var directory = transfer.Item.IsDirectory;
        var name = sourceParent.SequenceEqual(parent, ExplorerPathComparer)
            ? directory ? transfer.Item.Name + " copy" : SuggestExplorerCopyName(transfer.Item.Name) : transfer.Item.Name;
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
        _explorerCopyCancellation = cancellation;
        try
        {
            StatusText = $"Copying {transfer.Item.Name}...";
            await RunDocumentFileOperationAsync(async () =>
            {
                try
                {
                    if (directory)
                        await _workspaceFileService.CopyWorkspaceDirectoryAsync(transfer.Root, sourceParent, parent, transfer.SourceParts[^1], name,
                            cancellation.Token);
                    else
                        await _workspaceFileService.CopyWorkspaceFileAsync(transfer.Root, sourceParent, parent, transfer.SourceParts[^1], name,
                            cancellation.Token);
                }
                catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { return; }
                catch (Exception failure) when (IsWorkspaceFileError(failure) || failure is EntryPointNotFoundException)
                {
                    error = $"Could not paste {transfer.Item.Name}: {failure.Message}";
                    return;
                }
                if (!_isDisposing && request == Volatile.Read(ref _workspaceOpenRequest) && transfer.Root == WorkspaceFolderPath)
                {
                    var folderName = parent.Length == 0 ? "workspace root" : Path.Combine(parent);
                    RefreshFileExplorerCommand.Cancel();
                    await RefreshFileExplorerAsync(CancellationToken.None, null, copy:
                        new(destination, directory, parent, cancellation.IsCancellationRequested ? -1 : selection, $"Copied {name} to {folderName}."));
                }
            });
        }
        finally
        {
            if (ReferenceEquals(_explorerCopyCancellation, cancellation)) _explorerCopyCancellation = null;
        }
        return error;
    }

    private sealed record ExplorerTransfer(FileExplorerItemViewModel Item, string Root, string[] SourceParts,
        Func<bool> SourceIsCurrent, Func<string, Task<string?>>? Move);

    private sealed record ExplorerCopyReveal(string Path, bool IsDirectory, string[] DestinationParent, long SelectionRevision, string Status);
}
