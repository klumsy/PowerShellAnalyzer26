using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Application.Abstractions;

public interface IPowerShellSessionManager : IAsyncDisposable
{
    Task<IPowerShellSession> CreateSessionAsync(string name, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<LocalRunspaceInfo>> DiscoverLocalRunspacesAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<LocalRunspaceInfo>>([]);
}
