using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Application.Abstractions;

public interface ISnippetCatalog
{
    Task<IReadOnlyList<SnippetDefinition>> GetSnippetsAsync(CancellationToken cancellationToken = default);
}
