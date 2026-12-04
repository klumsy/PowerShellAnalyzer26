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
        return new WorkspaceQuickOpenViewModel(root, _workspaceFileDiscovery, IsCurrent, ApplyAsync, ReadSymbolsAsync);

        bool IsCurrent() => !_isDisposing && root == WorkspaceFolderPath && revision == _workspaceTreeRevision &&
            request == Volatile.Read(ref _workspaceOpenRequest);

        async Task<QuickOpenSymbolSource?> ReadSymbolsAsync(string path, Func<bool> stillRequested, CancellationToken token)
        {
            if (!await _workspaceFileDiscovery.CanOpenAsync(root, path, token) || !IsCurrent() || !stillRequested())
                return null;
            var draft = Documents.FirstOrDefault(document => PathsEqual(document.SourcePath, path));
            var textRevision = draft?.TextRevision;
            var pathRevision = draft?.SourcePathRevision;
            var source = draft?.Text ?? await _workspaceTextSearch.ReadSourceAsync(root, path, token);
            if (source is null || !stillRequested() || !SourceIsCurrent()) return null;
            var outline = await _workspaceSymbolIndex.BuildDocumentMapAsync(path, source, token);
            return stillRequested() && SourceIsCurrent()
                ? new(source, outline.Entries.Select(entry => entry.Symbol).ToArray(), outline.Notice, SourceIsCurrent)
                : null;

            bool SourceIsCurrent() => IsCurrent() && (draft is null ||
                Documents.Contains(draft) && draft.TextRevision == textRevision && draft.SourcePathRevision == pathRevision);
        }

        async Task<(bool Applied, WorkspaceSymbolNavigation? Navigation)> ApplyAsync(WorkspaceQuickOpenAction action,
            string path, QuickOpenCoordinate? coordinate, QuickOpenSymbolTarget? symbol, Func<bool> stillRequested,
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
            var hasDestination = coordinate is not null || symbol is not null;
            var opened = await OpenDocumentFromPathAsync(path, cancellationToken, StillCurrent,
                acceptsText: hasDestination ? ValidateDestination : null,
                onSelected: hasDestination ? SetDestination : null,
                readDocumentSource: symbol is null ? null : token => _workspaceTextSearch.ReadDocumentSourceAsync(root, path, token),
                recordSourceJump: true, preview: action == WorkspaceQuickOpenAction.Preview);
            return (opened, navigation);

            bool ValidateDestination(string text)
            {
                if (symbol is { } picked)
                {
                    offset = picked.Symbol.Offset;
                    return picked.Source.Text == text;
                }

                offset = coordinate!.Value.GetOffset(text);
                return true;
            }

            void SetDestination(DocumentTabViewModel document)
            {
                document.CaretOffset = offset;
                document.CaretLine = symbol?.Symbol.Line ?? coordinate!.Value.Line;
                document.CaretColumn = symbol?.Symbol.Column ?? coordinate!.Value.Column;
                navigation = new(document, offset);
            }

            Task<bool> CanOpenAsync() => _workspaceFileDiscovery.CanOpenAsync(root, path, cancellationToken);

            bool StillCurrent() => IsCurrent() && stillRequested() && symbol?.Source.IsCurrent() != false &&
                (action != WorkspaceQuickOpenAction.Preview && (coordinate is null && symbol is null) ||
                !_documentFileOperationInProgress && Interlocked.Read(ref _sourceRunIntent) == sourceIntent &&
                ReferenceEquals(origin, SelectedDocument) && origin?.TextRevision == textRevision);
        }
    }
}
