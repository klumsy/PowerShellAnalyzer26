using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    private async Task<string?> CopyExplorerBatchAsync(ExplorerTransfer transfer, string folder, string[] parent,
        Func<bool> destinationIsCurrent, Func<bool>? mayRevealCopy)
    {
        var plan = transfer.Sources.Select(source => (Source: source, Name: GetExplorerCopyName(source, parent))).ToArray();
        // Use portable name matching for the plan even on a case-sensitive volume.
        var outputNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (source, name) in plan)
        {
            if (!WorkspaceEntryName.IsPortable(name))
                return $"Cannot paste {source.Item.Name} with a non-portable name.";
            if (!outputNames.Add(name))
                return $"More than one selected item would be named {name}. Copy them separately.";
            if (source.Item.IsDirectory && GetMoveSegments(source.Item.FullPath, folder) is not null)
                return $"Choose a destination outside {source.Item.Name}.";
        }

        var selection = _fileExplorerSelectionRevision;
        var workspaceRequest = Volatile.Read(ref _workspaceOpenRequest);
        using var cancellation = new CancellationTokenSource();
        _explorerTransferCancellation = cancellation;
        var copied = 0;
        string? issue = null;
        try
        {
            StatusText = $"Checking the destination for {plan.Length} items...";
            await RunDocumentFileOperationAsync(async () =>
            {
                try
                {
                    var entries = await _workspaceFileService.GetEntriesAsync(folder, cancellation.Token);
                    cancellation.Token.ThrowIfCancellationRequested();
                    if (!CanContinue())
                    {
                        issue = "The staged selection or destination changed.";
                        return;
                    }
                    if (entries.FirstOrDefault(entry => outputNames.Contains(entry.Name)) is { } conflict)
                    {
                        issue = $"{conflict.Name} already exists in the destination. Nothing was copied.";
                        return;
                    }
                    if (Documents.FirstOrDefault(tab => tab.SourcePath is { } path &&
                        ExplorerPathComparer.Equals(Path.GetDirectoryName(path), folder) &&
                        outputNames.Contains(Path.GetFileName(path))) is { } open)
                    {
                        issue = $"A document named {open.Title} already uses that destination path. Nothing was copied.";
                        return;
                    }

                    foreach (var (source, name) in plan)
                    {
                        if (!CanContinue())
                        {
                            issue = "The staged selection or destination changed.";
                            break;
                        }
                        StatusText = $"Copying {copied + 1} of {plan.Length}: {source.Item.Name}...";
                        try
                        {
                            await CopyExplorerSourceAsync(transfer.Root, source, parent, name, cancellation.Token);
                            copied++;
                        }
                        catch (Exception error) when (IsWorkspaceFileError(error) || error is EntryPointNotFoundException)
                        {
                            issue = $"Could not copy {source.Item.Name}: {error.Message}";
                            break;
                        }
                    }
                }
                catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
                catch (Exception error) when (IsWorkspaceFileError(error))
                {
                    issue = $"Could not inspect the paste destination: {error.Message}";
                }

                if (!WorkspaceIsCurrent()) return;
                var status = copied == plan.Length ? $"Copied {copied} items to {DestinationLabel()}." :
                    $"Copied {copied} of {plan.Length} items. " +
                    (cancellation.IsCancellationRequested ? "Copy canceled. Completed copies were kept." : issue);
                if (copied == 0)
                {
                    if (cancellation.IsCancellationRequested) StatusText = status;
                    return;
                }

                // Each entry was published exclusively. If a later entry fails,
                // keep those complete copies and reconcile the Explorer only once.
                var first = plan[0];
                RefreshFileExplorerCommand.Cancel();
                await RefreshFileExplorerAsync(CancellationToken.None, null, copy: new(
                    Path.Combine(folder, first.Name), first.Source.Item.IsDirectory, parent, selection, status,
                    () => copied == plan.Length && !cancellation.IsCancellationRequested && mayRevealCopy?.Invoke() != false));
            });
        }
        finally
        {
            if (ReferenceEquals(_explorerTransferCancellation, cancellation)) _explorerTransferCancellation = null;
        }
        return copied == 0 && !cancellation.IsCancellationRequested ? issue : null;

        bool WorkspaceIsCurrent() => !_isDisposing && WorkspaceFolderPath == transfer.Root &&
            workspaceRequest == Volatile.Read(ref _workspaceOpenRequest);

        bool CanContinue() => !cancellation.IsCancellationRequested && WorkspaceIsCurrent() &&
            ReferenceEquals(_explorerTransfer, transfer) && destinationIsCurrent() &&
            transfer.Sources.All(source => source.IsCurrent());

        string DestinationLabel() => parent.Length == 0 ? "workspace root" : Path.Combine(parent);
    }
}
