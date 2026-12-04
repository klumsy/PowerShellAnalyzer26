using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    internal const int ExplorerOpenLimit = 24;
    private const int ExplorerOpenFileCharacters = 2 * 1024 * 1024;
    private const int ExplorerOpenBatchCharacters = 8 * 1024 * 1024;
    private CancellationTokenSource? _explorerBatchRead;
    private bool _publishingExplorerBatch;

    internal bool IsOpeningExplorerSelection => _explorerBatchRead is not null;
    internal bool CanOpenExplorerSelection => !_isDisposing && !_documentFileOperationInProgress &&
        _activeExplorerRelocation is null && _activeExplorerTrash is null;
    internal void CancelExplorerBatchOpen() => _explorerBatchRead?.Cancel();

    internal async Task<DocumentTabViewModel?> OpenExplorerSelectionAsync(IReadOnlyList<FileExplorerItemViewModel> selection,
        FileExplorerItemViewModel preferred, Func<bool> selectionIsCurrent)
    {
        if (!CanOpenExplorerSelection || !selectionIsCurrent()) return null;
        var files = selection.Where(item => !item.IsDirectory && !item.IsPlaceholder)
            .DistinctBy(item => item.FullPath, ExplorerPathComparer).ToArray();
        if (files.Length is 0 or > ExplorerOpenLimit)
        {
            StatusText = $"Select between 1 and {ExplorerOpenLimit} files to open.";
            return null;
        }

        var origin = SelectedDocument;
        var originRevision = origin?.TextRevision;
        var intent = Interlocked.Read(ref _sourceRunIntent);
        var existing = Documents.Where(tab => tab.SourcePath is not null).Select(tab => tab.SourcePath!)
            .ToHashSet(ExplorerPathComparer);
        _pendingExplorerFileOpen = null;
        InvalidatePendingExplorerFollow();
        CancelExplorerBatchOpen();
        using var cancellation = new CancellationTokenSource();
        _explorerBatchRead = cancellation;
        var results = new List<(FileExplorerItemViewModel Item, WorkspaceDocumentText? Source, string? Error)>(files.Length);
        var remaining = ExplorerOpenBatchCharacters;

        try
        {
            foreach (var file in files)
            {
                if (!await _uiDispatcher.InvokeAsync(IsCurrent)) return null;
                if (existing.Contains(file.FullPath))
                {
                    results.Add((file, null, null));
                    continue;
                }
                try
                {
                    var disk = remaining > 0
                        ? await _workspaceFileService.ReadDocumentTextWithinLimitAsync(file.FullPath,
                            Math.Min(remaining, ExplorerOpenFileCharacters), cancellation.Token).ConfigureAwait(false) : null;
                    if (disk is null)
                        results.Add((file, null, "Could not read the file or it exceeds the batch text limit."));
                    else if (disk.Text.Any(ch => char.IsControl(ch) && ch is not ('\r' or '\n' or '\t' or '\f')))
                        results.Add((file, null, "The file does not look like a text document."));
                    else
                    {
                        remaining -= disk.Text.Length;
                        results.Add((file, disk, null));
                    }
                }
                catch (Exception error) when (IsWorkspaceFileError(error))
                {
                    results.Add((file, null, error.Message));
                }
            }
            return await _uiDispatcher.InvokeAsync(Publish);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { return null; }
        finally
        {
            await _uiDispatcher.InvokeAsync(() =>
            {
                if (ReferenceEquals(_explorerBatchRead, cancellation)) _explorerBatchRead = null;
            });
        }

        DocumentTabViewModel? Publish()
        {
            // Publish only while the entire captured selection and editor intent
            // still match. Keep dirty tabs and select one document after the batch.
            if (!IsCurrent()) return null;
            var opened = 0;
            var skipped = 0;
            string? firstError = null;
            DocumentTabViewModel? activate = null;
            try
            {
                _publishingExplorerBatch = true;
                foreach (var (item, disk, error) in results)
                {
                    var tab = Documents.FirstOrDefault(document => PathsEqual(document.SourcePath, item.FullPath));
                    if (tab is null)
                    {
                        if (disk is null)
                        {
                            skipped++;
                            firstError ??= $"{item.Name}: {error ?? "The original tab was closed."}";
                            continue;
                        }
                        tab = CreateDocumentTab(item.Name, disk.Text, item.FullPath, disk.Encoding);
                        Documents.Add(tab);
                    }
                    tab.KeepOpen();
                    RememberOpenedDocument(tab);
                    if (activate is null || ReferenceEquals(preferred, item)) activate = tab;
                    opened++;
                }
                if (activate is not null) SelectedDocument = activate;
                StatusText = (files.Length == 1 && activate is not null ? $"Opened {activate.Title}." :
                    $"Opened {opened} selected {(opened == 1 ? "file" : "files")}.") +
                    (skipped == 0 ? "" : $" Skipped {skipped}. {firstError}");
                return activate;
            }
            finally { _publishingExplorerBatch = false; }
        }

        bool IsCurrent() => ReferenceEquals(_explorerBatchRead, cancellation) && !cancellation.IsCancellationRequested &&
            CanOpenExplorerSelection && selectionIsCurrent() &&
            intent == Interlocked.Read(ref _sourceRunIntent) && ReferenceEquals(origin, SelectedDocument) &&
            origin?.TextRevision == originRevision;
    }
}
