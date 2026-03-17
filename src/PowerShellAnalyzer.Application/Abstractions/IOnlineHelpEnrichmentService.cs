using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Application.Abstractions;

public interface IOnlineHelpEnrichmentService
{
    Task<HelpContent> EnrichAsync(HelpContent localHelp, CancellationToken cancellationToken = default);
}
