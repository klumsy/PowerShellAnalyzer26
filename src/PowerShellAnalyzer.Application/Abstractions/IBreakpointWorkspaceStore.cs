using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Application.Abstractions;

public interface IBreakpointWorkspaceStore
{
    Task<IReadOnlyList<SavedWorkspaceBreakpoint>> LoadAsync(
        string artifactRoot,
        CancellationToken cancellationToken = default);

    Task SaveAsync(
        string artifactRoot,
        IReadOnlyList<SavedWorkspaceBreakpoint> breakpoints,
        CancellationToken cancellationToken = default);
}
