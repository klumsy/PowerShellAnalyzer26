using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Application.Abstractions;

public interface IWorkspaceGitService
{
    Task<WorkspaceGitStatus> ReadStatusAsync(string workspace, CancellationToken cancellationToken);
    Task<WorkspaceDocumentText?> ReadBaselineAsync(WorkspaceGitStatus status, string relativePath, CancellationToken cancellationToken);
}
