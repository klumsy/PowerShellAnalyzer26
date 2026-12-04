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

        async Task<(bool Applied, WorkspaceSymbolNavigation? Navigation)> ApplyAsync(WorkspaceQuickOpenAction action,
            string path, QuickOpenCoordinate? coordinate, Func<bool> stillRequested,
            CancellationToken cancellationToken)
        {
            var origin = SelectedDocument;
            var textRevision = origin?.TextRevision;
            var sourceIntent = Interlocked.Read(ref _sourceRunIntent);
            if (!await CanOpenAsync())
            {
                throw new IOException("The file is no longer available in the workspace. Reopen Quick Open to rescan.");
            }
            if (!StillCurrent()) return (false, null);

            if (action == WorkspaceQuickOpenAction.Reveal)
            {
                string? failure = null;
                var revealed = await RevealExplorerPathAsync(path, automatic: false, StillCurrent, message => failure = message,
                    cancellationToken, CanOpenAsync);
                if (failure is not null) throw new IOException(failure);
                return (revealed, null);
            }

            WorkspaceSymbolNavigation? navigation = null;
            var offset = 0;
            var opened = await OpenDocumentFromPathAsync(path, cancellationToken, StillCurrent,
                acceptsText: coordinate is null ? null : ValidateCoordinate,
                onSelected: coordinate is null ? null : SetCoordinate,
                recordSourceJump: true, preview: action == WorkspaceQuickOpenAction.Preview);
            return (opened, navigation);

            bool ValidateCoordinate(string text)
            {
                offset = coordinate!.Value.GetOffset(text);
                return true;
            }

            void SetCoordinate(DocumentTabViewModel document)
            {
                document.CaretOffset = offset;
                document.CaretLine = coordinate!.Value.Line;
                document.CaretColumn = coordinate.Value.Column;
                navigation = new(document, offset);
            }

            Task<bool> CanOpenAsync() => _workspaceFileDiscovery.CanOpenAsync(root, path, cancellationToken);

            bool StillCurrent() => IsCurrent() && stillRequested() && (action != WorkspaceQuickOpenAction.Preview && coordinate is null ||
                !_documentFileOperationInProgress && Interlocked.Read(ref _sourceRunIntent) == sourceIntent &&
                ReferenceEquals(origin, SelectedDocument) && origin?.TextRevision == textRevision);
        }
    }
}
