using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public enum UnsavedDocumentChoice
{
    Cancel,
    Save,
    Discard,
    KeepDraft
}

internal interface IDocumentFileInteraction
{
    Task<UnsavedDocumentChoice> ConfirmCloseAsync(string title, string? path);
    Task<UnsavedDocumentChoice> ConfirmWindowCloseAsync(string title, string? path, bool canKeepDraft);
    Task<bool> ConfirmRevertAsync(string title, string path);
    Task<string?> PickSavePathAsync(string suggestedName, string? sourcePath);
}

public sealed partial class MainWindowViewModel
{
    private bool _documentFileOperationInProgress;

    internal IDocumentFileInteraction? DocumentFileInteraction { get; set; }
    internal bool IsDocumentFileOperationInProgress => _documentFileOperationInProgress;

    internal DocumentDiskComparisonViewModel? CaptureDiskComparison(DocumentTabViewModel? document) =>
        document is { SourcePath: { Length: > 0 } path } && IsOpenDocument(document) && !_documentFileOperationInProgress
            ? new(_workspaceFileService, path, document.Text, document.DiskBaseline.Document) : null;

    internal async Task<WorkspaceCloseReview?> ReviewWindowCloseAsync()
    {
        WorkspaceCloseReview? review = null;
        await RunDocumentFileOperationAsync(async () =>
        {
            review = await ReviewDirtyDocumentsAsync();
        });
        return review;
    }

    private async Task<WorkspaceCloseReview?> ReviewDirtyDocumentsAsync()
    {
        var pending = Documents.Where(document => document.IsDirty)
            .ToDictionary(document => document, document => (document.Text, Path: document.SourcePath));
        var saves = new List<DocumentTabViewModel>();
        var retained = new HashSet<DocumentTabViewModel>();
        var interaction = DocumentFileInteraction;

        // Collect all decisions before changing files or closing anything.
        foreach (var (document, snapshot) in pending)
        {
            if (interaction is null || !CanDiscardSnapshot(document, snapshot.Text, snapshot.Path, "close"))
            {
                return null;
            }

            var canKeepDraft = OwnsWorkspaceSession && snapshot.Text.Length <= WorkspaceSession.MaxDocumentCharacters;
            switch (await interaction.ConfirmWindowCloseAsync(document.Title, snapshot.Path, canKeepDraft))
            {
                case UnsavedDocumentChoice.Save:
                    saves.Add(document);
                    break;
                case UnsavedDocumentChoice.Discard:
                    break;
                case UnsavedDocumentChoice.KeepDraft when canKeepDraft:
                    retained.Add(document);
                    break;
                default:
                    return null;
            }
        }

        if (!AllDirtyDocumentsReviewed())
        {
            return null;
        }

        foreach (var document in saves)
        {
            var snapshot = pending[document];
            var createNew = string.IsNullOrWhiteSpace(snapshot.Path);
            var destination = createNew ? await interaction!.PickSavePathAsync(document.Title, snapshot.Path) : snapshot.Path;
            if (_isDisposing || !ReferenceEquals(interaction, DocumentFileInteraction) ||
                string.IsNullOrWhiteSpace(destination) || !AllDirtyDocumentsReviewed() ||
                !CanDiscardSnapshot(document, snapshot.Text, snapshot.Path, "close"))
            {
                return null;
            }

            try
            {
                if (!await SaveDocumentToPathAsync(document, destination, CancellationToken.None, createNew))
                {
                    return null;
                }
            }
            catch (OperationCanceledException)
            {
                StatusText = $"Save canceled for {document.Title}.";
                return null;
            }

            pending.Remove(document);
            if (!AllDirtyDocumentsReviewed())
            {
                return null;
            }
        }

        // Revalidate again at the actual closing callback, not just before the last await returns.
        return new(AllDirtyDocumentsReviewed, retained);

        bool AllDirtyDocumentsReviewed()
        {
            foreach (var document in Documents.Where(document => document.IsDirty))
            {
                if (!pending.TryGetValue(document, out var snapshot) ||
                    document.Text != snapshot.Text || document.SourcePath != snapshot.Path)
                {
                    StatusText = $"Did not close because {document.Title} has newer or unreviewed edits. Try closing again.";
                    return false;
                }
            }

            return true;
        }
    }

    public Task SaveSelectedDocumentAsync(CancellationToken cancellationToken = default) =>
        SelectedDocument is { } document
            ? RunDocumentFileOperationAsync(() => SaveDocumentAsync(document, saveAs: false, cancellationToken))
            : Task.CompletedTask;

    internal Task PickAndSaveSelectedDocumentAsAsync() =>
        SelectedDocument is { } document
            ? RunDocumentFileOperationAsync(() => SaveDocumentAsync(document, saveAs: true, CancellationToken.None))
            : Task.CompletedTask;

    public Task SaveSelectedDocumentAsAsync(string filePath, CancellationToken cancellationToken = default) =>
        SelectedDocument is { } document
            ? RunDocumentFileOperationAsync(() => SaveDocumentToPathAsync(document, filePath, cancellationToken))
            : Task.CompletedTask;

    public Task SaveAllDocumentsAsync(CancellationToken cancellationToken = default) =>
        RunDocumentFileOperationAsync(async () =>
        {
            var documents = Documents
                .Where(document => document.IsDirty && !string.IsNullOrWhiteSpace(document.SourcePath))
                .ToArray();

            foreach (var document in documents)
            {
                if (!await SaveDocumentToPathAsync(document, document.SourcePath!, cancellationToken))
                {
                    return;
                }
            }

            if (documents.Length > 0)
            {
                var summary = $"Saved {documents.Length} document{(documents.Length == 1 ? string.Empty : "s")}";
                StatusText = documents.Any(document => document.IsDirty)
                    ? $"{summary}; newer edits are still unsaved."
                    : $"{summary}.";
            }
        });

    public Task RevertSelectedDocumentAsync(CancellationToken cancellationToken = default) =>
        SelectedDocument is { } document
            ? RunDocumentFileOperationAsync(() => RevertDocumentAsync(document, cancellationToken))
            : Task.CompletedTask;

    private Task CloseDocumentAsync(DocumentTabViewModel? document) =>
        document is null ? Task.CompletedTask : RunDocumentFileOperationAsync(() => TryCloseDocumentAsync(document));

    private Task CloseOtherDocumentsAsync(DocumentTabViewModel? keep) =>
        RunDocumentFileOperationAsync(async () =>
        {
            if (keep is null || !Documents.Contains(keep))
            {
                return;
            }

            var others = Documents.Where(document => !ReferenceEquals(document, keep) && !document.IsPinned).ToArray();
            foreach (var document in others)
            {
                if (!await TryCloseDocumentAsync(document))
                {
                    return;
                }
            }

            StatusText = others.Length == 0
                ? "No other unpinned documents to close."
                : $"Closed {others.Length} other document{(others.Length == 1 ? string.Empty : "s")}.";
        });

    private async Task RunDocumentFileOperationAsync(Func<Task> operation)
    {
        // Serialize competing file actions, not editor changes or tab selection.
        if (_isDisposing || _documentFileOperationInProgress)
        {
            return;
        }

        _documentFileOperationInProgress = true;
        ReopenClosedEditorCommand.NotifyCanExecuteChanged();
        InvalidateExplorerWatchForDocumentOperation();
        ToggleBreakpointCommand.NotifyCanExecuteChanged();
        try
        {
            await operation();
        }
        finally
        {
            _documentFileOperationInProgress = false;
            ReopenClosedEditorCommand.NotifyCanExecuteChanged();
            ToggleBreakpointCommand.NotifyCanExecuteChanged();
            ResumeExplorerWatchAfterDocumentOperation();
            ScheduleOpenDiskChecks();
        }
    }

    private async Task<bool> TryCloseDocumentAsync(DocumentTabViewModel document)
    {
        if (!IsOpenDocument(document))
        {
            return false;
        }

        if (document.IsDirty)
        {
            var (text, path) = (document.Text, document.SourcePath);
            var choice = DocumentFileInteraction is { } interaction
                ? await interaction.ConfirmCloseAsync(document.Title, path)
                : UnsavedDocumentChoice.Cancel;

            switch (choice)
            {
                case UnsavedDocumentChoice.Save:
                    if (!await SaveDocumentAsync(document, saveAs: false, CancellationToken.None) || document.IsDirty)
                    {
                        return false;
                    }
                    break;
                case UnsavedDocumentChoice.Discard:
                    return await ApplyRecoveryProtectedDiscardAsync(document, removeTab: true,
                        () => CanDiscardSnapshot(document, text, path, "close"), () => FinishCloseDocument(document));
                default:
                    return false;
            }
        }

        return FinishCloseDocument(document);
    }

    private bool FinishCloseDocument(DocumentTabViewModel document)
    {
        if (!IsOpenDocument(document))
        {
            return false;
        }

        var index = Documents.IndexOf(document);
        var selected = SelectedDocument;
        RememberClosedEditor(document);
        Documents.RemoveAt(index);
        if (Documents.Count == 0)
        {
            CreateNewDocument();
        }
        else if (ReferenceEquals(selected, document) || SelectedDocument is null)
        {
            SelectedDocument = selected is not null && Documents.Contains(selected)
                ? selected
                : Documents[Math.Clamp(index - 1, 0, Documents.Count - 1)];
        }

        RefreshFileExplorerDirtyState();
        StatusText = $"Closed {document.Title}.";
        return true;
    }

    private async Task RevertDocumentAsync(DocumentTabViewModel document, CancellationToken cancellationToken)
    {
        if (!IsOpenDocument(document) || string.IsNullOrWhiteSpace(document.SourcePath))
        {
            return;
        }

        var (text, path, wasDirty) = (document.Text, document.SourcePath, document.IsDirty);
        if (wasDirty && (DocumentFileInteraction is not { } interaction ||
            !await interaction.ConfirmRevertAsync(document.Title, path)))
        {
            return;
        }

        if (!CanDiscardSnapshot(document, text, path, "revert"))
        {
            return;
        }

        try
        {
            var disk = await _workspaceFileService.ReadDocumentTextAsync(path, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (CanDiscardSnapshot(document, text, path, "revert"))
            {
                if (wasDirty)
                {
                    await ApplyRecoveryProtectedDiscardAsync(document, removeTab: false,
                        () => !cancellationToken.IsCancellationRequested && CanDiscardSnapshot(document, text, path, "revert"),
                        ApplyDiskText);
                    return;
                }
                if (!wasDirty && !string.Equals(text, disk.Text, StringComparison.Ordinal) &&
                    await ReloadSourceWithBreakpointsAsync(document, path, text, disk, cancellationToken))
                {
                    return;
                }
                ApplyDiskText();
            }

            void ApplyDiskText()
            {
                document.LoadPersistedText(disk.Text, path, disk.Encoding);
                StatusText = $"Reverted {document.Title}.";
            }
        }
        catch (Exception error) when (IsWorkspaceFileError(error))
        {
            StatusText = $"Could not revert {document.Title}: {error.Message}";
        }
    }

    private bool CanDiscardSnapshot(DocumentTabViewModel document, string text, string? path, string action)
    {
        if (!IsOpenDocument(document))
        {
            return false;
        }

        if (document.Text != text || document.SourcePath != path)
        {
            StatusText = $"Did not {action} {document.Title} because it changed. Retry to review the current changes.";
            return false;
        }

        return true;
    }

    private async Task<bool> SaveDocumentAsync(DocumentTabViewModel document, bool saveAs, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!IsOpenDocument(document))
        {
            return false;
        }

        var path = document.SourcePath;
        if (saveAs || string.IsNullOrWhiteSpace(path))
        {
            path = DocumentFileInteraction is { } interaction ? await interaction.PickSavePathAsync(document.Title, path) : null;
        }

        return !string.IsNullOrWhiteSpace(path) && await SaveDocumentToPathAsync(document, path, cancellationToken);
    }

    private async Task<bool> SaveDocumentToPathAsync(DocumentTabViewModel document, string filePath,
        CancellationToken cancellationToken, bool createNew = false)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!IsOpenDocument(document) || string.IsNullOrWhiteSpace(filePath))
        {
            return false;
        }

        if (Documents.Any(other => !ReferenceEquals(other, document) && PathsEqual(other.SourcePath, filePath)))
        {
            StatusText = $"Could not save {document.Title}: {Path.GetFileName(filePath)} is open in another tab.";
            return false;
        }

        var (savedText, sourcePath, baseline) = (document.Text, document.SourcePath, document.DiskBaseline);
        WorkspaceTextEncoding? writtenEncoding;
        try
        {
            if (PathsEqual(sourcePath, filePath))
            {
                var result = await _workspaceFileService.WriteExistingDocumentIfUnchangedAsync(filePath, baseline.Document, savedText, cancellationToken);
                if (result.Result != WorkspaceFileWriteResult.Saved)
                {
                    StatusText = result.Result == WorkspaceFileWriteResult.Missing
                        ? $"Save conflict: {document.Title} is missing. Use Save As to keep your edits in a new file."
                        : $"Save conflict: {document.Title} changed on disk. Use File > Compare with Disk to review or Merge Disk Changes to combine edits. Save As to a new file, or use File > Revert File.";
                    return false;
                }
                writtenEncoding = result.Encoding;
            }
            else
            {
                var sourceEncoding = baseline.Encoding;
                if (sourceEncoding is null && sourcePath is { } originalPath)
                {
                    // Older checkpoints and text-only navigation proofs may not carry an encoding.
                    // Use the disk format only when the same committed text still exists.
                    try
                    {
                        var original = await _workspaceFileService.ReadDocumentTextWithinLimitAsync(originalPath,
                            baseline.Text.Length, cancellationToken);
                        if (original?.Text == baseline.Text) sourceEncoding = original.Encoding;
                    }
                    catch (Exception error) when (IsWorkspaceFileError(error)) { }
                }
                var destination = new WorkspaceDocumentText(savedText, sourceEncoding);
                await _workspaceFileService.WriteDocumentTextAsync(filePath, destination, createNew, cancellationToken);
                writtenEncoding = destination.EncodingForWrite;
            }
        }
        catch (Exception error) when (IsWorkspaceFileError(error))
        {
            StatusText = $"Could not save {document.Title}: {error.Message}";
            return false;
        }

        if (!IsOpenDocument(document) || document.SourcePath != sourcePath)
        {
            return false;
        }

        document.MarkSaved(savedText, filePath, writtenEncoding ?? baseline.Encoding);
        if (!PathsEqual(sourcePath, filePath)) RememberOpenedDocument(document);
        StatusText = document.IsDirty
            ? $"Saved {document.Title}; newer edits are still unsaved."
            : $"Saved {document.Title}.";
        AddSavedFileToExplorer(filePath);
        RefreshFileExplorerDirtyState();
        return true;
    }

    private bool IsOpenDocument(DocumentTabViewModel document) => !_isDisposing && Documents.Contains(document);

    private static bool IsWorkspaceFileError(Exception error) =>
        error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException;
}

internal sealed record WorkspaceCloseReview(Func<bool> IsCurrent, IReadOnlySet<DocumentTabViewModel> RetainedDrafts);
