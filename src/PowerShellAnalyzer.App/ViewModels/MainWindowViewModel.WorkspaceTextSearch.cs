using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    internal WorkspaceTextSearchViewModel CreateWorkspaceTextSearch()
    {
        var root = WorkspaceFolderPath;
        var workspaceRequest = Volatile.Read(ref _workspaceOpenRequest);
        return new WorkspaceTextSearchViewModel(root, _workspaceTextSearch, IsCurrent, CaptureOpenBuffers, OpenAsync);

        bool IsCurrent() => !_isDisposing && root == WorkspaceFolderPath && workspaceRequest == Volatile.Read(ref _workspaceOpenRequest);

        IReadOnlyList<WorkspaceTextBuffer> CaptureOpenBuffers() => Documents
            .Where(document => document.SourcePath is not null)
            .Select(document => new WorkspaceTextBuffer(document.SourcePath!, document.Text, document.IsDirty)).ToArray();

        Task<bool> OpenAsync(WorkspaceTextMatch match, Func<bool> isRequestCurrent, CancellationToken token)
        {
            int? offset = null;
            // A closed buffer can never be replaced by whatever is currently on disk.
            return OpenDocumentFromPathAsync(match.FullPath, token,
                () => IsCurrent() && isRequestCurrent() && (!match.FromOpenBuffer || Documents.Any(document => PathsEqual(document.SourcePath, match.FullPath))),
                text => (offset = match.LocateIn(text)) is not null,
                document =>
                {
                    document.CaretLine = match.Line;
                    document.CaretColumn = match.Column;
                    document.CaretOffset = offset!.Value;
                },
                readToken => _workspaceTextSearch.ReadSourceAsync(root, match.FullPath, readToken), recordSourceJump: true);
        }
    }
}
