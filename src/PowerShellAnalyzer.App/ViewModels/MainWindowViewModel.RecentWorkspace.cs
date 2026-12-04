using CommunityToolkit.Mvvm.Input;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    private readonly IRecentWorkspaceStore _recentWorkspaceStore;
    private readonly List<ClosedEditor> _closedEditors = [];
    private RecentWorkspacePath[] _recentPaths = [];
    private readonly HashSet<RecentWorkspacePath> _forgottenDuringLoad = [];
    private bool _recentWorkspaceReady;
    private bool _recentWorkspaceTouched;
    private bool _clearRecentOnLoad;
    private long _recentWorkspaceRevision;
    private Task _recentWorkspaceWrite = Task.CompletedTask;

    public IAsyncRelayCommand ReopenClosedEditorCommand { get; }
    public bool HasRecentWorkspacePaths => _recentPaths.Length > 0;
    internal IReadOnlyList<RecentWorkspacePath> RecentWorkspacePaths => _recentPaths;

    internal IReadOnlyList<string> CapturePickerStartFolders(string? sourcePath, bool workspaceFirst = false)
    {
        var workspace = RecentWorkspacePath.Normalize(WorkspaceFolderPath);
        var document = ParentFolder(sourcePath);
        string?[] preferred = workspaceFirst ? [workspace, document] : [document, workspace];
        return preferred.Concat(_recentPaths.Select(item => item.IsFolder ? item.Path : ParentFolder(item.Path)))
            .OfType<string>()
            .Distinct(RecentWorkspacePath.PathComparer)
            .Take(6)
            .ToArray();

        static string? ParentFolder(string? path) =>
            RecentWorkspacePath.Normalize(path) is { } file ? Path.GetDirectoryName(file) : null;
    }

    private async Task RestoreRecentWorkspaceAsync()
    {
        IReadOnlyList<RecentWorkspacePath> stored;
        try { stored = await _recentWorkspaceStore.LoadAsync(_artifactRoot).ConfigureAwait(false); }
        catch (Exception error) when (IsWorkspaceSessionError(error) || error is NotSupportedException) { stored = []; }
        await _uiDispatcher.InvokeAsync(() =>
        {
            if (_isDisposing) return;
            _recentWorkspaceReady = true;
            if (!_clearRecentOnLoad)
                PublishRecentWorkspacePaths(_recentPaths.Concat(stored.Where(item =>
                    !_forgottenDuringLoad.Any(forgotten => SameRecentPath(forgotten, item)))));
            _forgottenDuringLoad.Clear();
            if (_recentWorkspaceTouched) QueueRecentWorkspaceWrite();
        });
    }

    private void RememberWorkspacePath(string? path, bool isFolder)
    {
        if (RecentWorkspacePath.Normalize(path) is not { } normalized) return;
        var row = new RecentWorkspacePath(normalized, isFolder);
        if (_recentPaths.FirstOrDefault() == row) return;
        PublishRecentWorkspacePaths(_recentPaths.Prepend(row));
        MarkRecentWorkspaceChanged();
    }

    internal void ForgetWorkspacePath(RecentWorkspacePath row)
    {
        if (_isDisposing || !_recentPaths.Any(existing => SameRecentPath(existing, row))) return;
        if (!_recentWorkspaceReady) _forgottenDuringLoad.Add(row);
        PublishRecentWorkspacePaths(_recentPaths.Where(existing => !SameRecentPath(existing, row)));
        if (!row.IsFolder) ForgetClosedEditor(row.Path);
        MarkRecentWorkspaceChanged();
    }

    internal void ClearRecentWorkspace()
    {
        if (_isDisposing) return;
        _clearRecentOnLoad = true;
        _closedEditors.Clear();
        PublishRecentWorkspacePaths([]);
        ReopenClosedEditorCommand.NotifyCanExecuteChanged();
        MarkRecentWorkspaceChanged();
    }

    private void PublishRecentWorkspacePaths(IEnumerable<RecentWorkspacePath> paths)
    {
        var files = new HashSet<string>(RecentWorkspacePath.PathComparer);
        var folders = new HashSet<string>(RecentWorkspacePath.PathComparer);
        _recentPaths = paths.Where(item => item.IsFolder
            ? folders.Count < RecentWorkspacePath.FolderLimit && folders.Add(item.Path)
            : files.Count < RecentWorkspacePath.FileLimit && files.Add(item.Path)).ToArray();
        OnPropertyChanged(nameof(RecentWorkspacePaths));
        OnPropertyChanged(nameof(HasRecentWorkspacePaths));
    }

    private void MarkRecentWorkspaceChanged()
    {
        _recentWorkspaceTouched = true;
        QueueRecentWorkspaceWrite();
    }

    private void QueueRecentWorkspaceWrite()
    {
        if (!_recentWorkspaceReady || !OwnsWorkspaceSession || _isDisposing) return;
        var revision = Interlocked.Increment(ref _recentWorkspaceRevision);
        var snapshot = _recentPaths;
        var pending = _recentWorkspaceWrite;
        _recentWorkspaceWrite = Task.Run(async () =>
        {
            await pending.ConfigureAwait(false);
            if (revision != Volatile.Read(ref _recentWorkspaceRevision)) return;
            try { await _recentWorkspaceStore.SaveAsync(_artifactRoot, snapshot).ConfigureAwait(false); }
            catch (Exception error) when (IsWorkspaceSessionError(error) || error is NotSupportedException)
            {
                await _uiDispatcher.InvokeAsync(() =>
                {
                    if (!_isDisposing && revision == Volatile.Read(ref _recentWorkspaceRevision))
                        StatusText = $"Could not save recent workspace history: {error.Message}";
                });
            }
        });
    }

    internal async Task<bool> OpenRecentWorkspacePathAsync(RecentWorkspacePath row, CancellationToken token)
    {
        var opened = false;
        await RunDocumentFileOperationAsync(async () =>
        {
            if (!_recentPaths.Any(current => SameRecentPath(current, row))) return;
            try
            {
                if (row.IsFolder)
                    opened = await OpenWorkspaceFolderAsync(row.Path, token);
                else
                    opened = await OpenDocumentFromPathAsync(row.Path, token, () =>
                        _recentPaths.Any(current => SameRecentPath(current, row)), recordSourceJump: true);
            }
            catch (Exception error) when (IsWorkspaceFileError(error))
            {
                StatusText = $"Could not open {Path.GetFileName(row.Path)}: {error.Message}";
            }
        });
        return opened;
    }

    private bool CanReopenClosedEditor() => !_isDisposing && !_documentFileOperationInProgress && _closedEditors.Count > 0;

    private async Task ReopenClosedEditorAsync()
    {
        if (!CanReopenClosedEditor()) return;
        await RunDocumentFileOperationAsync(async () =>
        {
            var entry = _closedEditors[0];
            var origin = SelectedDocument;
            var revision = Volatile.Read(ref _sourceRunIntent);
            var documentRevision = origin?.TextRevision;
            var originCaret = origin?.CaretOffset;
            var alreadyOpen = Documents.FirstOrDefault(document => PathsEqual(document.SourcePath, entry.Path));
            try
            {
                await OpenDocumentFromPathAsync(entry.Path, CancellationToken.None,
                    () => _closedEditors.Contains(entry) && revision == Volatile.Read(ref _sourceRunIntent) &&
                        SelectedDocument == origin && origin?.TextRevision == documentRevision && origin?.CaretOffset == originCaret,
                    onSelected: document =>
                    {
                        if (!ReferenceEquals(alreadyOpen, document))
                        {
                            if (entry.Pinned && Documents.IndexOf(document) is >= 0 and var index)
                                SetDocumentPin(document, index, true);
                            RestoreClosedEditorCaret(document, entry);
                            RestoreTabBookmarks(document, entry.Bookmarks);
                        }
                        SourceNavigationRequested?.Invoke(new(document, document.CaretOffset));
                    }, recordSourceJump: true);
            }
            catch (Exception error) when (IsWorkspaceFileError(error))
            {
                // A missing file should not block all earlier closed editors. Its path stays in Open Recent.
                if (error is FileNotFoundException or DirectoryNotFoundException) ForgetClosedEditor(entry.Path);
                StatusText = $"Could not reopen {Path.GetFileName(entry.Path)}: {error.Message}";
            }
        });
    }

    private void RememberClosedEditor(DocumentTabViewModel document)
    {
        if (document.IsPreview || RecentWorkspacePath.Normalize(document.SourcePath) is not { } path) return;
        ForgetClosedEditor(path);
        _closedEditors.Insert(0, new(path, document.CaretLine, document.CaretColumn, document.IsPinned,
            document.IsDirty ? null : CaptureTabBookmarks(document.Text, document.BookmarkLines)));
        if (_closedEditors.Count > RecentWorkspacePath.FileLimit) _closedEditors.RemoveAt(_closedEditors.Count - 1);
        if (!_recentPaths.Any(row => !row.IsFolder && RecentWorkspacePath.PathComparer.Equals(row.Path, path)))
            RememberWorkspacePath(path, isFolder: false);
        ReopenClosedEditorCommand.NotifyCanExecuteChanged();
    }

    private void RememberOpenedDocument(DocumentTabViewModel document)
    {
        if (document.IsPreview || document.SourcePath is not { } path) return;
        ForgetClosedEditor(path);
        RememberWorkspacePath(path, isFolder: false);
    }

    private void ForgetClosedEditor(string path)
    {
        if (_closedEditors.RemoveAll(entry => PathsEqual(entry.Path, path)) != 0)
            ReopenClosedEditorCommand.NotifyCanExecuteChanged();
    }

    private static void RestoreClosedEditorCaret(DocumentTabViewModel document, ClosedEditor entry)
    {
        var text = document.Text.AsSpan();
        var offset = 0;
        for (var line = 1; line < entry.Line; line++)
        {
            var next = text[offset..].IndexOfAny('\r', '\n');
            if (next < 0) { offset = text.Length; break; }
            offset += next + 1;
            if (text[offset - 1] == '\r' && offset < text.Length && text[offset] == '\n') offset++;
        }
        var remaining = text[offset..].IndexOfAny('\r', '\n');
        if (remaining < 0) remaining = text.Length - offset;
        RestoreCaret(document, offset + Math.Clamp(entry.Column - 1, 0, remaining));
    }

    private static bool SameRecentPath(RecentWorkspacePath left, RecentWorkspacePath right) =>
        left.IsFolder == right.IsFolder && RecentWorkspacePath.PathComparer.Equals(left.Path, right.Path);

    private sealed record ClosedEditor(string Path, int Line, int Column, bool Pinned, WorkspaceTabBookmarks? Bookmarks);
}
