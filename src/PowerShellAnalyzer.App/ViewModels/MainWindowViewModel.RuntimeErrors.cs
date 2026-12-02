using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    internal Func<RuntimeErrorSource, Func<bool>, CancellationToken, Task<WorkspaceSymbolNavigation?>> CreateRuntimeErrorNavigator(
        RunspaceTabViewModel runspace, ConsoleTranscriptBlockViewModel block)
    {
        var root = WorkspaceFolderPath;
        var workspaceRequest = Volatile.Read(ref _workspaceOpenRequest);
        return NavigateAsync;

        async Task<WorkspaceSymbolNavigation?> NavigateAsync(RuntimeErrorSource source, Func<bool> requestIsCurrent, CancellationToken token)
        {
            if (source is not { FilePath: { } path, SourceFingerprint: { } fingerprint, Line: > 0, Column: > 0 } ||
                !Path.IsPathFullyQualified(path) || !IsCurrent()) return null;
            DocumentTabViewModel? opened = null;
            return await OpenDocumentFromPathAsync(path, token, IsCurrent,
                text => RuntimeErrorSource.Fingerprint(text) == fingerprint, Select,
                readToken => string.IsNullOrEmpty(root) ? Task.FromResult<string?>(null) :
                    _workspaceTextSearch.ReadSourceAsync(root, path, readToken), recordSourceJump: true) && opened is not null
                ? new(opened, opened.CaretOffset) : null;

            bool IsCurrent() => !_isDisposing && !_documentFileOperationInProgress && !token.IsCancellationRequested &&
                ReferenceEquals(SelectedRunspace, runspace) && runspace.TranscriptBlocks.Contains(block) &&
                workspaceRequest == Volatile.Read(ref _workspaceOpenRequest) && root == WorkspaceFolderPath && requestIsCurrent();

            void Select(DocumentTabViewModel document)
            {
                opened = document;
                MoveCaretToLine(document, source.Line, source.Column);
            }
        }
    }
}
