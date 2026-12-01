using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Application.Abstractions;

public interface IWorkspaceSessionStore
{
    Task<IDisposable?> TryAcquireAsync(string profileRoot, CancellationToken cancellationToken);
    Task<WorkspaceSession?> LoadAsync(string profileRoot, CancellationToken cancellationToken);
    Task<IWorkspaceSessionCheckpoint> PrepareAsync(string profileRoot, WorkspaceSession session, CancellationToken cancellationToken);
}

public interface IWorkspaceSessionCheckpoint : IDisposable
{
    // The prepared file is complete. Publish it atomically at the final close callback.
    void Commit();
}
