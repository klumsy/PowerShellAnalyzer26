using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    private readonly IWorkspaceGitService? _workspaceGit;
    private CancellationTokenSource? _explorerGitRequest;
    private WorkspaceGitStatus? _explorerGitStatus;
    private IReadOnlyDictionary<string, GitDecoration> _gitDecorations = new Dictionary<string, GitDecoration>();
    private bool _explorerGitEnabled;
    private string _explorerGitMessage = "Enable for this folder only if you trust its Git configuration. Git can use configured filters.";
    public bool ExplorerGitEnabled => _explorerGitEnabled;
    public bool ExplorerGitAvailable => _workspaceGit is not null;
    public string ExplorerGitMessage => _explorerGitMessage;
    internal WorkspaceGitStatus? ExplorerGitStatus => _explorerGitStatus;

    internal async Task EnableExplorerGitAsync(string reviewedFolder)
    {
        if (!Path.IsPathFullyQualified(reviewedFolder) || WorkspaceFolderPath != reviewedFolder || _workspaceGit is null || _isDisposing)
            return;
        SetProperty(ref _explorerGitEnabled, true, nameof(ExplorerGitEnabled));
        await RefreshExplorerGitAsync();
    }

    internal void DisableExplorerGit()
    {
        _explorerGitRequest?.Cancel();
        _explorerGitRequest = null;
        var wasEnabled = ExplorerGitEnabled;
        SetProperty(ref _explorerGitEnabled, false, nameof(ExplorerGitEnabled));
        _explorerGitStatus = null;
        OnPropertyChanged(nameof(ExplorerGitStatus));
        _gitDecorations = new Dictionary<string, GitDecoration>();
        if (wasEnabled) UpdateExplorerGitDecorations();
        SetProperty(ref _explorerGitMessage, "Enable for this folder only if you trust its Git configuration. Git can use configured filters.",
            nameof(ExplorerGitMessage));
    }

    internal async Task RefreshExplorerGitAsync()
    {
        if (_workspaceGit is not { } service || !ExplorerGitEnabled || _isDisposing) return;
        var root = WorkspaceFolderPath;
        using var request = new CancellationTokenSource();
        _explorerGitRequest?.Cancel();
        _explorerGitRequest = request;
        SetProperty(ref _explorerGitMessage, "Reading local Git status...", nameof(ExplorerGitMessage));
        try
        {
            var status = await Task.Run(() => service.ReadStatusAsync(root, request.Token), request.Token).ConfigureAwait(false);
            if (status.WorkspacePath != root) return;
            var decorations = await Task.Run(() => BuildGitDecorations(status, request.Token), request.Token).ConfigureAwait(false);
            await _uiDispatcher.InvokeAsync(() =>
            {
                if (IsCurrent()) Publish(status, decorations);
            });
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
        {
            await _uiDispatcher.InvokeAsync(() =>
            {
                if (IsCurrent()) Publish(new(root, "", null, [], "Git status could not be read."), new Dictionary<string, GitDecoration>());
            });
        }
        finally
        {
            await _uiDispatcher.InvokeAsync(() =>
            {
                if (ReferenceEquals(_explorerGitRequest, request)) _explorerGitRequest = null;
            });
        }

        bool IsCurrent() => !_isDisposing && !request.IsCancellationRequested && ExplorerGitEnabled &&
            root == WorkspaceFolderPath && ReferenceEquals(_explorerGitRequest, request);

        void Publish(WorkspaceGitStatus status, IReadOnlyDictionary<string, GitDecoration> decorations)
        {
            _explorerGitStatus = status;
            _gitDecorations = decorations;
            UpdateExplorerGitDecorations();
            var message = status.Error ?? (status.Entries.Count == 0 ? "No Git changes in this folder." :
                $"{status.Entries.Count:N0} changed {(status.Entries.Count == 1 ? "path" : "paths")} in this folder.");
            SetProperty(ref _explorerGitMessage, message, nameof(ExplorerGitMessage));
            OnPropertyChanged(nameof(ExplorerGitStatus));
        }
    }

    private void UpdateExplorerGitDecorations()
    {
        foreach (var item in EnumerateFileExplorerItems(FileExplorerItems)) ApplyExplorerGitDecoration(item);
    }

    private void ApplyExplorerGitDecoration(FileExplorerItemViewModel item)
    {
        if (ExplorerGitEnabled && GetRelativeExplorerPath(item) is { } path &&
            _gitDecorations.TryGetValue(GitRelativePath(path), out var decoration))
        {
            item.SetGitDecoration(decoration.Badge, decoration.Description);
        }
        else item.SetGitDecoration("", "");
    }

    private static string GitRelativePath(string path) => path.Replace(Path.DirectorySeparatorChar, '/');

    private static IReadOnlyDictionary<string, GitDecoration> BuildGitDecorations(WorkspaceGitStatus status, CancellationToken token)
    {
        var decorations = new Dictionary<string, GitDecoration>(ExplorerPathComparer);
        foreach (var entry in status.Entries)
        {
            token.ThrowIfCancellationRequested();
            decorations[entry.Path] = new(entry.Badge, entry.Description, 0);
            var end = entry.Path.LastIndexOf('/');
            while (end > 0)
            {
                var folder = entry.Path[..end];
                var children = decorations.GetValueOrDefault(folder);
                var count = (children?.Count ?? 0) + 1;
                var conflict = entry.IsConflict || children?.Badge == "!";
                decorations[folder] = new(conflict ? "!" : "+", $"Git: {count:N0} changed {(count == 1 ? "path" : "paths")} in this folder" +
                    (conflict ? "; contains conflicts" : ""), count);
                end = folder.LastIndexOf('/');
            }
        }
        return decorations;
    }

    internal bool CanCompareExplorerGitFile(FileExplorerItemViewModel item) => ExplorerGitEnabled && _folderSearchRoot is not null &&
        _explorerGitStatus is { Error: null, Head: not null } && !item.IsDirectory;

    internal ExplorerFileComparisonViewModel? CaptureExplorerGitComparison(FileExplorerItemViewModel item, Func<bool> selectionIsCurrent)
    {
        var selectionRevision = _fileExplorerSelectionRevision;
        if (!CanCompareExplorerGitFile(item) || _workspaceGit is not { } git || _explorerGitStatus is not { Head: { } head } status ||
            _folderSearchRoot is not { } anchor || !IsCurrent() || ReadExplorerComparisonInput(item, anchor) is not { } current) return null;
        var path = GitRelativePath(current.RelativePath);
        var entry = status.Entries.FirstOrDefault(candidate => ExplorerPathComparer.Equals(candidate.Path, path));
        var baseline = new ExplorerFileComparisonViewModel.Input(entry?.OriginalPath ?? path, false,
            token => Task.Run(() => git.ReadBaselineAsync(status, entry?.Path ?? path, token), token), IsCurrent);
        return new(baseline, current, IsCurrent, gitCommit: head[..Math.Min(12, head.Length)]);

        bool IsCurrent() => !_isDisposing && ExplorerGitEnabled && ReferenceEquals(_folderSearchRoot, anchor) &&
            _explorerGitStatus?.Head == head && WorkspaceFolderPath == status.WorkspacePath &&
            selectionRevision == _fileExplorerSelectionRevision && selectionIsCurrent();
    }

    internal async Task<bool> RevealExplorerGitChangeAsync(WorkspaceGitStatus status, WorkspaceGitEntry entry,
        Func<bool> stillSelected, Action<string> reportFailure, CancellationToken token)
    {
        if (entry.IsDeleted || !IsCurrentGitChange(status, entry) || GetGitChangePath(status, entry) is not { } path) return false;
        return await RevealExplorerPathAsync(path, automatic: false,
            stillRequested: () => IsCurrentGitChange(status, entry) && stillSelected(), reportFailure, token);
    }

    internal ExplorerFileComparisonViewModel? CaptureGitChangeComparison(WorkspaceGitStatus status,
        WorkspaceGitEntry entry, Func<bool> stillSelected)
    {
        if (status.Head is not { } head || _folderSearchRoot is not { } anchor || _workspaceGit is not { } git ||
            !IsCurrent() || GetGitChangePath(status, entry) is not { } path || !HasGitBaselinePath(entry) || HasRecreatedGitPath(status, entry))
            return null;

        var baseline = new ExplorerFileComparisonViewModel.Input(entry.OriginalPath ?? entry.Path, false,
            token => Task.Run(() => git.ReadBaselineAsync(status, entry.Path, token), token), IsCurrent);
        var current = ReadExplorerComparisonInput(path, entry.Path, IsCurrent, anchor,
            entry.IsDeleted ? ReadDeletionAsync : null, entry.IsDeleted ? "Current (deleted at Git scan)" : null);
        return new(baseline, current, IsCurrent, gitCommit: head[..Math.Min(12, head.Length)]);

        bool IsCurrent() => ReferenceEquals(anchor, _folderSearchRoot) && IsCurrentGitChange(status, entry) && stillSelected();

        async Task<WorkspaceDocumentText?> ReadDeletionAsync(CancellationToken token)
        {
            // An unreadable file is not proof of deletion. Verify the recorded status with Git again.
            var latest = await Task.Run(() => git.ReadStatusAsync(status.WorkspacePath, token), token).ConfigureAwait(false);
            return latest is { Error: null } && latest.Head == head && latest.WorkspacePath == status.WorkspacePath &&
                latest.Entries.Contains(entry) && !HasRecreatedGitPath(latest, entry) ? new(string.Empty, null) : null;
        }
    }

    internal static bool HasGitBaselinePath(WorkspaceGitEntry entry) =>
        entry.OriginalPath is not null || entry.IndexStatus is not ('R' or 'C') && entry.WorktreeStatus is not ('R' or 'C');

    internal static bool HasRecreatedGitPath(WorkspaceGitStatus status, WorkspaceGitEntry entry) =>
        entry.IsDeleted && status.Entries.Any(other => !other.IsDeleted && ExplorerPathComparer.Equals(entry.Path, other.Path));

    private bool IsCurrentGitChange(WorkspaceGitStatus status, WorkspaceGitEntry entry) =>
        !_isDisposing && ExplorerGitEnabled && ReferenceEquals(_explorerGitStatus, status) && status.Error is null &&
        status.WorkspacePath == WorkspaceFolderPath && status.Entries.Contains(entry);

    private static string? GetGitChangePath(WorkspaceGitStatus status, WorkspaceGitEntry entry)
    {
        if (entry.Path.Contains('\0') || entry.Path.Split('/').Any(segment => segment is "" or "." or ".." ||
            segment.Equals(".git", StringComparison.OrdinalIgnoreCase) ||
            OperatingSystem.IsWindows() && segment.AsSpan().ContainsAny('\\', ':'))) return null;
        var path = Path.Combine(status.WorkspacePath, entry.Path.Replace('/', Path.DirectorySeparatorChar));
        return GetWorkspaceFileSegments(status.WorkspacePath, path) is { Length: > 0 } ? path : null;
    }

    private sealed record GitDecoration(string Badge, string Description, int Count);
}
