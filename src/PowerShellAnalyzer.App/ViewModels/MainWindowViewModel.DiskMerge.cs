using PowerShellAnalyzer.Application.Services;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    internal DocumentDiskMergeViewModel? CaptureDiskMerge(DocumentTabViewModel document,
        Func<string, DocumentDiskBaseline, string, DocumentTextMerge.Composition, bool> applyEditor)
    {
        if (!IsOpenDocument(document) || !ReferenceEquals(SelectedDocument, document) ||
            document.SourcePath is not { Length: > 0 } path || _documentFileOperationInProgress || _activeExplorerRelocation is not null)
            return null;

        var baseline = document.DiskBaseline;
        var text = document.Text;
        var textRevision = document.TextRevision;
        var pathRevision = document.SourcePathRevision;
        return new(path, baseline.Text, text, ReadDiskAsync, ApplyAsync);

        Task<string?> ReadDiskAsync(CancellationToken token) =>
            _workspaceFileService.ReadTextWithinLimitAsync(path, DocumentTextComparison.CharacterLimit, token);

        bool IsCurrent() => IsOpenDocument(document) && ReferenceEquals(SelectedDocument, document) &&
            document.TextRevision == textRevision && document.SourcePathRevision == pathRevision && document.SourcePath == path &&
            ReferenceEquals(document.DiskBaseline, baseline) && _activeExplorerRelocation is null;

        async Task<string?> ApplyAsync(string disk, DocumentTextMerge.Composition composition, CancellationToken token)
        {
            const string stale = "The editor or file on disk changed. Open Merge Disk Changes again to review. Nothing was edited.";
            if (token.IsCancellationRequested || !IsCurrent()) return stale;
            string? result = "A file operation is active. Reopen the merge to try again.";
            await RunDocumentFileOperationAsync(async () =>
            {
                string? current;
                try { current = await ReadDiskAsync(token); }
                catch (Exception error) when (IsWorkspaceFileError(error))
                {
                    result = "Could not recheck the disk file. Nothing was edited: " + error.Message;
                    return;
                }
                if (token.IsCancellationRequested || !IsCurrent() || current != disk || !applyEditor(text, baseline, disk, composition))
                {
                    result = stale;
                    return;
                }

                StatusText = document.IsDirty ? $"Merged disk changes into {document.Title}. Save to write the merged draft." :
                    $"{document.Title} now matches the file on disk.";
                result = null;
            });
            return result;
        }
    }
}
