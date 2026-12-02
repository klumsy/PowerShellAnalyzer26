using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Application.Abstractions;

public interface IRunspaceProfileStore
{
    Task<RunspaceStartupProfile> LoadAsync(string profileRoot, CancellationToken cancellationToken = default);
    Task SaveAsync(string profileRoot, RunspaceStartupProfile edited, CancellationToken cancellationToken = default);
}
