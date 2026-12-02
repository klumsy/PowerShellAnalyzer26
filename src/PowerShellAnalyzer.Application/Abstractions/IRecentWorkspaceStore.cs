using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Application.Abstractions;

public interface IRecentWorkspaceStore
{
    Task<IReadOnlyList<RecentWorkspacePath>> LoadAsync(string profileRoot, CancellationToken token = default);
    Task SaveAsync(string profileRoot, IReadOnlyList<RecentWorkspacePath> rows, CancellationToken token = default);
}
