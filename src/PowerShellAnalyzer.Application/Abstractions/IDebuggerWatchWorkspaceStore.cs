using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Application.Abstractions;

public interface IDebuggerWatchWorkspaceStore
{
    Task<DebuggerWatchWorkspace?> LoadAsync(string profileRoot, CancellationToken token);
    Task SaveAsync(string profileRoot, DebuggerWatchWorkspace workspace, CancellationToken token);
    Task ForgetAsync(string profileRoot, CancellationToken token);
}
