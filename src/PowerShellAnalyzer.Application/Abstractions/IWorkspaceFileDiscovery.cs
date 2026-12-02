using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Application.Abstractions;

public interface IWorkspaceFileDiscovery
{
    Task<WorkspaceFileSnapshot> ScanAsync(string root, CancellationToken cancellationToken,
        Func<string, bool>? includeDirectory = null, Func<string, bool>? includeFile = null,
        Func<string, bool, bool>? includePath = null);

    Task<bool> CanOpenAsync(string root, string filePath, CancellationToken cancellationToken);
}
