using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Application.Abstractions;

public interface IWorkspaceFileDiscovery
{
    Task<WorkspaceFileSnapshot> ScanAsync(string root, CancellationToken cancellationToken);

    Task<bool> CanOpenAsync(string root, string filePath, CancellationToken cancellationToken);
}
