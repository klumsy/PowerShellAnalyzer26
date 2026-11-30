using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Application.Abstractions;

public interface IWorkspaceTextSearch
{
    Task<WorkspaceTextSearchResults> FindAsync(string root, string query, bool matchCase,
        IReadOnlyList<WorkspaceTextBuffer> openBuffers, CancellationToken cancellationToken);

    Task<string?> ReadSourceAsync(string root, string filePath, CancellationToken cancellationToken);
}
