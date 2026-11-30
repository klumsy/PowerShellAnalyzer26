using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    internal WorkspaceTextSearchViewModel CreateWorkspaceTextSearch()
    {
        var root = WorkspaceFolderPath;
        var workspaceRequest = Volatile.Read(ref _workspaceOpenRequest);
        return new WorkspaceTextSearchViewModel(root, _workspaceTextSearch, IsCurrent, CaptureDrafts, OpenAsync);

        bool IsCurrent() => !_isDisposing && root == WorkspaceFolderPath && workspaceRequest == Volatile.Read(ref _workspaceOpenRequest);

        IReadOnlyList<WorkspaceTextDraft> CaptureDrafts() => Documents
            .Where(document => document is { IsDirty: true, SourcePath: not null })
            .Select(document => new WorkspaceTextDraft(document.SourcePath!, document.Text)).ToArray();

        Task<bool> OpenAsync(WorkspaceTextMatch match, Func<bool> isRequestCurrent, CancellationToken token)
        {
            // A closed draft can never be replaced by whatever is currently on disk.
            return OpenDocumentFromPathAsync(match.FullPath, token,
                () => IsCurrent() && isRequestCurrent() && (!match.FromDraft || Documents.Any(document => PathsEqual(document.SourcePath, match.FullPath))),
                match.StillMatches, document => MoveCaretToLine(document, match.Line, match.Column),
                readToken => _workspaceTextSearch.ReadSourceAsync(root, match.FullPath, readToken));
        }
    }
}
