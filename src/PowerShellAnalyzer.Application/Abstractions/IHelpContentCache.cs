using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Application.Abstractions;

public interface IHelpContentCache
{
    Task<HelpContent> GetOrAddAsync(string commandName, Func<CancellationToken, Task<HelpContent>> factory, CancellationToken cancellationToken = default);
}
