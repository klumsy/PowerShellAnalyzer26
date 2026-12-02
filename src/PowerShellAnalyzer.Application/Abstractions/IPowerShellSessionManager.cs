using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Application.Abstractions;

public interface IPowerShellSessionManager : IAsyncDisposable
{
    Task<IPowerShellSession> CreateSessionAsync(string name, CancellationToken cancellationToken = default);

    ValueTask CloseSessionAsync(IPowerShellSession session) => session.DisposeAsync();

    Task<IReadOnlyList<LocalRunspaceInfo>> DiscoverLocalRunspacesAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<LocalRunspaceInfo>>([]);

    Task<IReadOnlyList<LocalPowerShellProcess>> DiscoverLocalPowerShellProcessesAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<LocalPowerShellProcess>>([]);

    Task<IReadOnlyList<LocalRunspaceInfo>> DiscoverProcessRunspacesAsync(LocalPowerShellProcess process,
        CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<LocalRunspaceInfo>>([]);
}
