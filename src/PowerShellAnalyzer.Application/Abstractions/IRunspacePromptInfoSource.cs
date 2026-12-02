using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Application.Abstractions;

public interface IRunspacePromptInfoSource
{
    Task<RunspacePromptInfo> GetPromptInfoAsync(CancellationToken cancellationToken = default);
}
