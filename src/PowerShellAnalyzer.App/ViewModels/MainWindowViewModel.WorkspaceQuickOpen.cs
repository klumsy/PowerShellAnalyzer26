namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    public bool CanOpenWorkspaceQuickOpen => !_isDisposing && Path.IsPathFullyQualified(WorkspaceFolderPath);

    internal event Action? WorkspaceFolderCommitted;

    internal WorkspaceQuickOpenViewModel CreateWorkspaceQuickOpen()
    {
        var root = WorkspaceFolderPath;
        var request = Volatile.Read(ref _workspaceOpenRequest);
        var revision = _workspaceTreeRevision;
        return new WorkspaceQuickOpenViewModel(root, _workspaceFileDiscovery, IsCurrent, OpenAsync);

        bool IsCurrent() => !_isDisposing && root == WorkspaceFolderPath && revision == _workspaceTreeRevision &&
            request == Volatile.Read(ref _workspaceOpenRequest);

        async Task<bool> OpenAsync(string path, CancellationToken cancellationToken)
        {
            if (!await _workspaceFileDiscovery.CanOpenAsync(root, path, cancellationToken).ConfigureAwait(false))
            {
                throw new IOException("The file is no longer available in the workspace. Reopen Quick Open to rescan.");
            }

            return await OpenDocumentFromPathAsync(path, cancellationToken, IsCurrent, recordSourceJump: true).ConfigureAwait(false);
        }
    }
}
