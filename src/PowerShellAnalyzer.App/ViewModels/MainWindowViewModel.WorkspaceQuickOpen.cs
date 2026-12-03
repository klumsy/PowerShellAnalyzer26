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
        return new WorkspaceQuickOpenViewModel(root, _workspaceFileDiscovery, IsCurrent, ApplyAsync);

        bool IsCurrent() => !_isDisposing && root == WorkspaceFolderPath && revision == _workspaceTreeRevision &&
            request == Volatile.Read(ref _workspaceOpenRequest);

        async Task<bool> ApplyAsync(WorkspaceQuickOpenAction action, string path, Func<bool> stillRequested,
            CancellationToken cancellationToken)
        {
            var origin = SelectedDocument;
            var textRevision = origin?.TextRevision;
            var sourceIntent = Interlocked.Read(ref _sourceRunIntent);
            if (!await CanOpenAsync())
            {
                throw new IOException("The file is no longer available in the workspace. Reopen Quick Open to rescan.");
            }
            if (!StillCurrent()) return false;

            if (action == WorkspaceQuickOpenAction.Reveal)
            {
                string? failure = null;
                var revealed = await RevealExplorerPathAsync(path, automatic: false, StillCurrent, message => failure = message,
                    cancellationToken, CanOpenAsync);
                if (failure is not null) throw new IOException(failure);
                return revealed;
            }

            return await OpenDocumentFromPathAsync(path, cancellationToken, StillCurrent, recordSourceJump: true,
                preview: action == WorkspaceQuickOpenAction.Preview);

            Task<bool> CanOpenAsync() => _workspaceFileDiscovery.CanOpenAsync(root, path, cancellationToken);

            bool StillCurrent() => IsCurrent() && stillRequested() && (action != WorkspaceQuickOpenAction.Preview ||
                !_documentFileOperationInProgress && Interlocked.Read(ref _sourceRunIntent) == sourceIntent &&
                ReferenceEquals(origin, SelectedDocument) && origin?.TextRevision == textRevision);
        }
    }
}
