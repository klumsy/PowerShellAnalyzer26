namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    private const string ExplorerFileSystemPrefix = @"Microsoft.PowerShell.Core\FileSystem::";
    private long _revealRunspaceLocationRevision;

    internal bool CanUseWorkspaceRunspaceLocation =>
        Path.IsPathFullyQualified(WorkspaceFolderPath) && SelectedRunspace is { } runspace && CanUseRunspaceLocation(runspace);

    internal Func<Task>? CaptureExplorerRunspaceLocation(FileExplorerItemViewModel? item = null)
    {
        if (!CanUseWorkspaceRunspaceLocation || SelectedRunspace is not { } runspace) return null;
        var root = WorkspaceFolderPath;
        var workspace = Volatile.Read(ref _workspaceOpenRequest);
        var execution = runspace.LatestExecutionRequestId;
        var row = item is null ? null : CaptureExplorerRow(item);
        if (item is not null && row is null) return null;
        var directory = item is null ? root : item.IsDirectory ? item.FullPath : Path.GetDirectoryName(item.FullPath);
        if (directory is null || ExplorerDirectorySegments(root, directory) is not { } segments) return null;

        return async () =>
        {
            if (!IsCurrent() || runspace.Session.CaptureProviderLocationContext() is not { } context) return;
            if (await CheckLocationDirectoryAsync(root, segments) is { } error)
            {
                if (IsCurrent()) StatusText = error;
                return;
            }
            if (IsCurrent())
                await SetRunspaceLocationAsync(runspace, ExplorerFileSystemPrefix + directory, context);
        };

        bool IsCurrent() => CanUseRunspaceLocation(runspace) && execution == runspace.LatestExecutionRequestId &&
            workspace == Volatile.Read(ref _workspaceOpenRequest) && PathsEqual(WorkspaceFolderPath, root) &&
            row?.IsCurrent() != false;
    }

    internal async Task RevealRunspaceLocationInExplorerAsync()
    {
        if (!CanUseWorkspaceRunspaceLocation || SelectedRunspace is not { } runspace ||
            runspace.Session.CaptureProviderLocationContext() is not { } context) return;
        var revision = ++_revealRunspaceLocationRevision;
        var workspace = Volatile.Read(ref _workspaceOpenRequest);
        var tree = _workspaceTreeRevision;
        var selection = _fileExplorerSelectionRevision;
        var reveal = _fileExplorerRevealRevision;
        var root = WorkspaceFolderPath;
        var execution = runspace.LatestExecutionRequestId;
        var location = runspace.CurrentLocationPath;
        var directory = await runspace.Session.TryGetFileSystemLocationAsync(context);
        if (!StillReading()) return;
        if (directory is null)
        {
            StatusText = "The active runspace is not at an available FileSystem location.";
            return;
        }
        if (ExplorerDirectorySegments(root, directory) is not { } segments)
        {
            StatusText = "The runspace location is outside the current workspace.";
            return;
        }
        var error = await CheckLocationDirectoryAsync(root, segments);
        if (!StillReading()) return;
        if (error is not null)
        {
            StatusText = error;
            return;
        }
        if (segments.Length == 0)
        {
            ++_fileExplorerRevealRevision;
            InvalidatePendingExplorerFollow();
            ShowDocumentMap = false;
            IsFileExplorerVisible = true;
            SetFileExplorerSelection(null);
            StatusText = "The active runspace is at the workspace root.";
            return;
        }

        await RevealExplorerPathAsync(directory, automatic: false, stillRequested: IsCurrent, revealDirectory: true);

        bool StillReading() => IsCurrent() && reveal == _fileExplorerRevealRevision && selection == _fileExplorerSelectionRevision;
        bool IsCurrent() => CanUseRunspaceLocation(runspace) && revision == _revealRunspaceLocationRevision &&
            execution == runspace.LatestExecutionRequestId && location == runspace.CurrentLocationPath &&
            workspace == Volatile.Read(ref _workspaceOpenRequest) && PathsEqual(WorkspaceFolderPath, root) &&
            tree == _workspaceTreeRevision;
    }

    private static string[]? ExplorerDirectorySegments(string root, string directory) =>
        PathsEqual(Path.TrimEndingDirectorySeparator(root), Path.TrimEndingDirectorySeparator(directory))
            ? [] : GetWorkspaceFileSegments(root, directory);

    private static async Task<string?> CheckLocationDirectoryAsync(string root, string[] segments)
    {
        try
        {
            await Task.Run(() => RequireUnlinkedWorkspaceDirectory(root, segments));
            return null;
        }
        catch (Exception error) when (IsWorkspaceFileError(error))
        {
            return $"Workspace folder unavailable: {error.Message}";
        }
    }
}
