using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Application.Abstractions;

public interface IWorkspaceTextSearch
{
    Task<WorkspaceTextSearchResults> FindAsync(string root, string query, bool matchCase,
        IReadOnlyList<WorkspaceTextBuffer> openBuffers, CancellationToken cancellationToken,
        WorkspaceSearchPathFilter? files = null, WorkspaceRegexOptions? regex = null);

    Task<string?> ReadSourceAsync(string root, string filePath, CancellationToken cancellationToken);

    async Task<WorkspaceDocumentText?> ReadDocumentSourceAsync(string root, string filePath, CancellationToken cancellationToken) =>
        await ReadSourceAsync(root, filePath, cancellationToken).ConfigureAwait(false) is { } text ? new(text) : null;

    // A null capture means scoped search is unavailable, not that the caller can use a path fallback.
    Task<IWorkspaceFolderSearchRoot?> CaptureFolderSearchRootAsync(string root, CancellationToken cancellationToken) =>
        Task.FromResult<IWorkspaceFolderSearchRoot?>(null);
}

public interface IWorkspaceFolderSearchRoot : IDisposable
{
    Task<WorkspaceTextSearchResults> FindAsync(string folder, string query, bool matchCase,
        IReadOnlyList<WorkspaceTextBuffer> openBuffers, CancellationToken cancellationToken,
        WorkspaceSearchPathFilter? files = null, WorkspaceRegexOptions? regex = null);

    Task<WorkspaceFolderTextSource?> ReadSourceAsync(string folder, string path, CancellationToken cancellationToken);

    // Read one explicit Explorer file, without the search extension filter.
    Task<WorkspaceDocumentText?> ReadExplicitFileAsync(string path, CancellationToken cancellationToken) =>
        Task.FromResult<WorkspaceDocumentText?>(null);
}
