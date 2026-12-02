using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Application.Services;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    private readonly WorkspaceDiagnosticsService _workspaceDiagnostics;

    internal WorkspaceProblemScope? CaptureWorkspaceProblemScope(bool folder = true, WorkspaceDiagnosticTarget? target = null,
        Func<bool>? targetIsCurrent = null)
    {
        if (_isDisposing || folder && !CanOpenWorkspaceQuickOpen || targetIsCurrent?.Invoke() == false)
            return null;

        var root = WorkspaceFolderPath;
        var request = Volatile.Read(ref _workspaceOpenRequest);
        return new(folder ? root : null, () => !_isDisposing && root == WorkspaceFolderPath &&
            request == Volatile.Read(ref _workspaceOpenRequest) && targetIsCurrent?.Invoke() != false, target);
    }

    internal Task<WorkspaceDiagnosticScan> ScanWorkspaceProblemsAsync(WorkspaceProblemScope scope,
        IReadOnlyList<WorkspaceSymbolBuffer> buffers, CancellationToken token) =>
        _workspaceDiagnostics.ScanAsync(scope.Root!, buffers, token, scope.Target);

    internal Task<WorkspaceDiagnosticScan> AnalyzeWorkspaceProblemsAsync(WorkspaceProblemScope scope,
        IReadOnlyList<WorkspaceSymbolBuffer> buffers, CancellationToken token) =>
        _workspaceDiagnostics.AnalyzeAsync(scope.Root, buffers, token);

    internal bool HasOpenProblemPath(string path) => Documents.Any(document => PathsEqual(document.SourcePath, path));

    internal Task<bool> OpenVerifiedProblemSourceAsync(WorkspaceProblemScope scope, WorkspaceSource source,
        Func<bool> stillCurrent, Action<DocumentTabViewModel> opened, CancellationToken token) =>
        source.Path is not { } path || scope.Root is not { } root ? Task.FromResult(false) :
            OpenDocumentFromPathAsync(path, token, () => scope.IsCurrent() && stillCurrent() && !HasOpenProblemPath(path),
                text => string.Equals(text, source.Text, StringComparison.Ordinal), opened,
                readToken => _workspaceTextSearch.ReadSourceAsync(root, path, readToken));

    internal void ApplyWorkspaceProblemFeedback(DocumentTabViewModel document, ScriptParseResult result,
        IReadOnlyList<ParseIssueViewModel> issues)
    {
        CancelDocumentParse(document);
        document.SetOutline(result);
        document.SetParseFeedback(FormatParseFeedback(issues.Count, result.IsSyntaxOnly), issues);
    }

    internal sealed record WorkspaceProblemScope(string? Root, Func<bool> IsCurrent, WorkspaceDiagnosticTarget? Target = null);
}
