using Microsoft.Extensions.DependencyInjection;
using PowerShellAnalyzer.Application.Abstractions;

namespace PowerShellAnalyzer.Infrastructure;

public static class InfrastructureServiceCollectionExtensions
{
    public static IServiceCollection AddPowerShellAnalyzerInfrastructure(this IServiceCollection services, string contentRoot)
    {
        services.AddSingleton<ISnippetCatalog>(_ => new FileSnippetCatalog(Path.Combine(contentRoot, "Agentworking", "Snippets")));
        services.AddSingleton<IWorkspaceFileService, WorkspaceFileService>();
        return services;
    }
}
