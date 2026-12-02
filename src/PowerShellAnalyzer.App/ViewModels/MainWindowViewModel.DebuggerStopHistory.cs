using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    internal Func<DebuggerStopArchive.RecordedSourceTarget, Func<bool>, CancellationToken, Task<WorkspaceSymbolNavigation?>>
        CreateStopHistoryNavigator(Func<bool> ownerIsCurrent)
    {
        var runspace = SelectedRunspace;
        var root = WorkspaceFolderPath;
        var workspaceRequest = Volatile.Read(ref _workspaceOpenRequest);
        var workingCopies = Path.Combine(_artifactRoot, "DebugSessions");
        return NavigateAsync;

        async Task<WorkspaceSymbolNavigation?> NavigateAsync(DebuggerStopArchive.RecordedSourceTarget source,
            Func<bool> requestIsCurrent, CancellationToken token)
        {
            if (!IsCurrent()) return null;
            DocumentTabViewModel? opened = null;
            return await OpenDocumentFromPathAsync(source.Path, token, IsCurrent,
                text => RuntimeErrorSource.Fingerprint(text) == source.Fingerprint, Select, ReadSavedSourceAsync,
                recordSourceJump: true, includeWorkingCopy: true) && opened is not null
                ? new(opened, opened.CaretOffset) : null;

            bool IsCurrent() => !_isDisposing && !_documentFileOperationInProgress && !token.IsCancellationRequested &&
                ReferenceEquals(SelectedRunspace, runspace) && workspaceRequest == Volatile.Read(ref _workspaceOpenRequest) &&
                root == WorkspaceFolderPath && ownerIsCurrent() && requestIsCurrent();

            Task<string?> ReadSavedSourceAsync(CancellationToken readToken) => string.IsNullOrEmpty(root) ||
                WorkspaceDiagnosticTarget.Create(workingCopies, source.Path, isFolder: false) is not null
                ? Task.FromResult<string?>(null) : _workspaceTextSearch.ReadSourceAsync(root, source.Path, readToken);

            void Select(DocumentTabViewModel document)
            {
                opened = document;
                MoveCaretToLine(document, source.Line, source.Column);
            }
        }
    }
}
