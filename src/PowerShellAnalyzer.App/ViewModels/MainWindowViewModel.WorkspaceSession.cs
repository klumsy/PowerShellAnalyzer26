using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    private const int MaxRestoredSource = 8 * 1024 * 1024;
    private readonly IWorkspaceSessionStore _workspaceSessionStore;
    private IDisposable? _workspaceSessionLease;
    private bool _workspaceSessionReady;
    private bool _workbenchLayoutTouched;
    private bool _applyingWorkbenchLayout;

    internal Func<WorkbenchLayout>? ReadWorkbenchLayout { get; set; }
    internal Action? RefreshEditorViewState { get; set; }
    internal event Action<WorkbenchLayout>? RestoreWorkbenchLayoutRequested;

    internal void NoteWorkbenchLayoutChange()
    {
        if (_applyingWorkbenchLayout) return;
        _workbenchLayoutTouched = true;
        QueueRecoveryCheckpoint();
    }

    internal bool WorkspaceSessionEnabled { get; }
    internal bool OwnsWorkspaceSession => _workspaceSessionLease is not null;
    internal bool IsRestoringWorkspaceSession => WorkspaceSessionEnabled && !_workspaceSessionReady;

    internal async Task<PreparedWorkspaceClose?> PrepareWorkspaceCloseAsync(WorkspaceCloseReview review)
    {
        if (!OwnsWorkspaceSession) return null;

        RefreshEditorViewState?.Invoke();
        var tabs = Documents.Select(document => new TabWitness(document, document.TextRevision, document.SourcePathRevision,
            document.CaretOffset, document.IsDirty, document.IsPreview, document.IsPinned, document.DiskBaseline,
            document.BookmarkLines.ToArray(), document.PrimaryOutlineViewState, document.SecondaryOutlineViewState,
            document.PrimaryEditorViewState, document.SecondaryEditorViewState)).ToArray();
        var selected = SelectedDocument;
        var folder = CanOpenWorkspaceQuickOpen ? WorkspaceFolderPath : null;
        var folderRevision = Volatile.Read(ref _workspaceOpenRequest);
        var explorerVisible = IsFileExplorerVisible;
        var explorer = CaptureExplorerSession(folder);
        var explorerSelectionRevision = _fileExplorerSelectionRevision;
        var explorerDisclosureRevision = _explorerSessionDisclosureRevision;
        var layout = ReadWorkbenchLayout?.Invoke();
        var crashRecovery = WorkspaceCrashRecoveryEnabled;
        var snapshots = new List<WorkspaceSessionTab>();
        var remainingFolds = WorkspaceTabFolds.MaxPerSession;
        var active = -1;
        foreach (var tab in tabs)
        {
            var document = tab.Document;
            var retained = review.RetainedDrafts.Contains(document);
            var path = document.SourcePath;
            if (tab.Preview || path is null && !retained) continue;
            if (ReferenceEquals(document, selected)) active = snapshots.Count;
            snapshots.Add(new(document.Title, path is null ? null : Path.GetFullPath(path), tab.Caret,
                retained ? document.Text : null,
                retained && path is not null ? HashSource(document.LastSavedText) : null,
                path is null ? document.RecoveredFromPath : null)
            {
                IsPinned = tab.Pinned,
                Encoding = tab.Baseline.Encoding,
                Bookmarks = retained || !tab.Dirty ? CaptureTabBookmarks(document.Text, tab.Bookmarks) : null,
                Folds = retained || !tab.Dirty
                    ? CaptureTabFolds(document.Text, tab.TextRevision, tab.PrimaryFolds, tab.SecondaryFolds, ref remainingFolds) : null,
                EditorView = retained || !tab.Dirty
                    ? CaptureTabEditorView(document.Text, tab.TextRevision, tab.PrimaryView, tab.SecondaryView) : null
            });
        }
        var checkpoint = await _workspaceSessionStore.PrepareAsync(_artifactRoot,
            new WorkspaceSession(folder, explorerVisible, snapshots, active, crashRecovery) { Layout = layout, Explorer = explorer }, CancellationToken.None);
        return new(checkpoint, IsCurrent);

        bool IsCurrent()
        {
            RefreshEditorViewState?.Invoke();
            return !_isDisposing && ReferenceEquals(selected, SelectedDocument) && explorerVisible == IsFileExplorerVisible &&
                explorerSelectionRevision == _fileExplorerSelectionRevision && explorerDisclosureRevision == _explorerSessionDisclosureRevision &&
                crashRecovery == WorkspaceCrashRecoveryEnabled && layout == ReadWorkbenchLayout?.Invoke() &&
                folderRevision == Volatile.Read(ref _workspaceOpenRequest) && folder == (CanOpenWorkspaceQuickOpen ? WorkspaceFolderPath : null) &&
                tabs.Select(tab => tab.Document).SequenceEqual(Documents) &&
                tabs.All(tab => tab.Document.TextRevision == tab.TextRevision && tab.Document.SourcePathRevision == tab.PathRevision &&
                    tab.Document.IsDirty == tab.Dirty && tab.Document.IsPreview == tab.Preview && tab.Document.IsPinned == tab.Pinned &&
                    tab.Document.CaretOffset == tab.Caret && ReferenceEquals(tab.Document.DiskBaseline, tab.Baseline) &&
                    tab.Bookmarks.SequenceEqual(tab.Document.BookmarkLines) &&
                    ReferenceEquals(tab.PrimaryFolds, tab.Document.PrimaryOutlineViewState) &&
                    ReferenceEquals(tab.SecondaryFolds, tab.Document.SecondaryOutlineViewState) &&
                    tab.PrimaryView == tab.Document.PrimaryEditorViewState && tab.SecondaryView == tab.Document.SecondaryEditorViewState);
        }
    }

    private async Task<string?> RestoreWorkspaceSessionAsync()
    {
        var request = Volatile.Read(ref _workspaceOpenRequest);
        try
        {
            if (await _workspaceSessionStore.TryAcquireAsync(_artifactRoot, CancellationToken.None).ConfigureAwait(false) is not { } lease)
                return "This workspace profile is in use. This window will not restore or checkpoint it.";
            await _uiDispatcher.InvokeAsync(() =>
            {
                if (_isDisposing) lease.Dispose();
                else _workspaceSessionLease = lease;
            });
            if (_isDisposing) return null;

            var watchNotice = await RestoreWatchWorkspaceAsync().ConfigureAwait(false);
            await RestoreRecentWorkspaceAsync().ConfigureAwait(false);
            await RestoreSavedCommandHistoryAsync().ConfigureAwait(false);

            if (await _workspaceSessionStore.LoadAsync(_artifactRoot, CancellationToken.None).ConfigureAwait(false) is not { } session)
                return watchNotice;

            var restored = new List<RestoredTab>();
            var available = MaxRestoredSource;
            var skipped = 0;
            for (var index = 0; index < session.Tabs.Count && !_isDisposing; index++)
            {
                var entry = session.Tabs[index];
                var disk = entry.Path is { } path && available > 0
                    ? await ReadRestoredTextAsync(path, Math.Min(available, WorkspaceSession.MaxDocumentCharacters)).ConfigureAwait(false)
                    : null;
                // A save may finish before the next automatic checkpoint. If the
                // complete draft is already on disk, restore that file as clean.
                if (session.IsCrashCheckpoint && entry.Draft is not null && entry.Draft == disk?.Text)
                    entry = entry with { Draft = null, SavedTextHash = null };
                if (entry.Draft is null && disk is null)
                {
                    skipped++;
                    continue;
                }
                var attached = entry.Path is not null && disk is not null &&
                    (entry.Draft is null || string.Equals(entry.SavedTextHash, HashSource(disk.Text), StringComparison.OrdinalIgnoreCase) &&
                        (entry.Encoding is null || disk.Encoding is null || entry.Encoding == disk.Encoding));
                if (attached) available -= disk!.Text.Length;
                restored.Add(new(entry, attached ? disk : null, attached ? entry.Path : null, index == session.ActiveTab));
            }

            string? summary = null;
            await _uiDispatcher.InvokeAsync(async () =>
            {
                if (_isDisposing) return;
                WorkspaceCrashRecoveryEnabled = session.CrashRecoveryEnabled;
                var expectedRequest = request;
                var restoreLayout = CanRestoreLayout(request);
                var folderUnavailable = false;
                if (restoreLayout && session.Folder is { } folder)
                {
                    expectedRequest++;
                    await OpenWorkspaceFolderAsync(folder, CancellationToken.None, recordRecent: false,
                        commitIfCurrent: CanRestoreLayout, explorerState: session.Explorer);
                    folderUnavailable = WorkspaceFolderPath != folder;
                    restoreLayout = CanRestoreLayout(expectedRequest);
                }
                if (_isDisposing) return;

                DocumentTabViewModel? active = null;
                var added = 0;
                var recovered = 0;
                foreach (var tab in restored)
                {
                    if (!restoreLayout && tab.Entry.Draft is null) continue;
                    // Startup file actions take precedence over saved layout, but not over retained text.
                    var collision = tab.Path is not null && Documents.Any(document => PathsEqual(document.SourcePath, tab.Path));
                    var detached = tab.Entry.Path is not null && (tab.Path is null || collision);
                    var title = detached ? $"{tab.Entry.Title} (Recovered)" : tab.Entry.Title;
                    var document = CreateDocumentTab(title, detached ? string.Empty : tab.Disk?.Text ?? string.Empty,
                        detached ? null : tab.Path, tab.Disk?.Encoding ?? tab.Entry.Encoding);
                    document.IsPinned = tab.Entry.IsPinned;
                    document.AwaitingFirstRestoredParse = true;
                    document.RecoveredFromPath = detached ? tab.Entry.Path : tab.Entry.RecoveredFromPath;
                    if (tab.Entry.Draft is { } draft)
                    {
                        document.Text = draft;
                        document.IsDirty = true;
                        recovered++;
                    }
                    RestoreTabBookmarks(document, tab.Entry.Bookmarks);
                    RestoreTabFolds(document, tab.Entry.Folds);
                    RestoreCaret(document, tab.Entry.Caret);
                    RestoreTabEditorView(document, tab.Entry.EditorView);
                    Documents.Insert(document.IsPinned ? Documents.TakeWhile(open => open.IsPinned).Count() : Documents.Count, document);
                    added++;
                    if (tab.IsActive) active = document;
                }
                if (restoreLayout)
                {
                    SelectedDocument = active ?? Documents.FirstOrDefault();
                    RefreshFileExplorerDirtyState();
                    RestoreWorkspacePresentation(session);
                    RevealRestoredExplorerSelection();
                    var tabs = added == 1 ? "tab" : "tabs";
                    var drafts = recovered == 1 ? "draft" : "drafts";
                    summary = session.IsCrashCheckpoint
                        ? $"Recovered {added} {tabs} ({recovered} {drafts}) after an unexpected exit."
                        : $"Restored {added} {tabs} ({recovered} {drafts}).";
                    if (skipped > 0) summary += $" Could not reopen {skipped} saved tabs.";
                    if (folderUnavailable) summary += " The previous folder is unavailable.";
                }
                else if (added > 0)
                {
                    SelectedDocument ??= active ?? Documents.FirstOrDefault();
                    summary = $"Recovered {recovered} drafts without replacing the newly opened workspace.";
                }
                if (session.OmittedDrafts > 0)
                    summary = $"{summary}{Omissions(session.OmittedDrafts)}".TrimStart();
            });
            return watchNotice is null ? summary : summary is null ? watchNotice : $"{summary} {watchNotice}";
        }
        catch (Exception error) when (IsWorkspaceSessionError(error))
        {
            return $"Could not restore the workspace: {error.Message}";
        }
        finally
        {
            await _uiDispatcher.InvokeAsync(() =>
            {
                _workspaceSessionReady = true;
                if (!_isDisposing && OwnsWorkspaceSession) TrackWorkspaceRecovery();
                ToggleWorkspaceCrashRecoveryCommand.NotifyCanExecuteChanged();
                OnPropertyChanged(nameof(CanChangeWatchWorkspace));
            });
        }

        bool CanRestoreLayout(long expected) => !_isDisposing && Documents.Count == 0 &&
            Volatile.Read(ref _workspaceOpenRequest) == expected;
    }

    private void RestoreWorkspacePresentation(WorkspaceSession session)
    {
        if (_workbenchLayoutTouched) return;
        _applyingWorkbenchLayout = true;
        try
        {
            IsFileExplorerVisible = session.ExplorerVisible;
            if (session.Layout is { } layout && layout.IsUsable())
            {
                IsPropertyPaneVisible = layout.InspectorVisible;
                RestoreWorkbenchLayoutRequested?.Invoke(layout);
            }
        }
        finally { _applyingWorkbenchLayout = false; }
    }

    private async Task<WorkspaceDocumentText?> ReadRestoredTextAsync(string path, int maxCharacters)
    {
        try
        {
            return await _workspaceFileService.ReadDocumentTextWithinLimitAsync(path, maxCharacters).ConfigureAwait(false);
        }
        catch (Exception error) when (IsWorkspaceSessionError(error) || error is NotSupportedException)
        {
            return null;
        }
    }

    private static void RestoreCaret(DocumentTabViewModel document, int oldOffset)
    {
        var offset = Math.Clamp(oldOffset, 0, document.Text.Length);
        if (offset > 0 && offset < document.Text.Length && document.Text[offset - 1] == '\r' && document.Text[offset] == '\n')
            offset--;
        var line = 1;
        var column = 1;
        for (var index = 0; index < offset; index++)
        {
            if (document.Text[index] is '\r' or '\n')
            {
                if (document.Text[index] == '\r' && index + 1 < offset && document.Text[index + 1] == '\n') index++;
                line++;
                column = 1;
            }
            else column++;
        }
        document.CaretLine = line;
        document.CaretColumn = column;
        document.CaretOffset = offset;
    }

    internal static bool IsWorkspaceSessionError(Exception error) =>
        error is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or JsonException;

    private static string HashSource(string text) => Convert.ToHexString(SHA256.HashData(MemoryMarshal.AsBytes(text.AsSpan())));

    private sealed record RestoredTab(WorkspaceSessionTab Entry, WorkspaceDocumentText? Disk, string? Path, bool IsActive);
    private sealed record TabWitness(DocumentTabViewModel Document, long TextRevision, long PathRevision, int Caret, bool Dirty,
        bool Preview, bool Pinned, DocumentDiskBaseline Baseline, int[] Bookmarks,
        DocumentOutlineViewState? PrimaryFolds, DocumentOutlineViewState? SecondaryFolds,
        EditorPaneViewState? PrimaryView, EditorPaneViewState? SecondaryView);
}

internal sealed record PreparedWorkspaceClose(IWorkspaceSessionCheckpoint Checkpoint, Func<bool> IsCurrent) : IDisposable
{
    public void Dispose() => Checkpoint.Dispose();
}
