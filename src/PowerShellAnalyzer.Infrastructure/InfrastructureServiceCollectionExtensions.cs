using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using PowerShellAnalyzer.Application.Abstractions;

namespace PowerShellAnalyzer.Infrastructure;

public static class InfrastructureServiceCollectionExtensions
{
    public static IServiceCollection AddPowerShellAnalyzerInfrastructure(this IServiceCollection services, string contentRoot)
    {
        var snippetDirectory = Path.Combine(contentRoot, "snippets");
        services.AddSingleton<ISnippetCatalog>(provider => new FileSnippetCatalog(
            Directory.Exists(snippetDirectory) ? snippetDirectory : Path.Combine(AppContext.BaseDirectory, "snippets"),
            provider.GetService<ILogger<FileSnippetCatalog>>()));
        services.AddSingleton<IWorkspaceFileService, WorkspaceFileService>();
        services.AddSingleton<IWorkspaceTrashService, WorkspaceTrashService>();
        services.AddSingleton<IWorkspaceFileDiscovery, WorkspaceFileDiscovery>();
        services.AddSingleton<IWorkspaceTextSearch, WorkspaceTextSearch>();
        services.AddSingleton<IWorkspaceGitService, WorkspaceGitService>();
        services.AddSingleton<IBreakpointWorkspaceStore, JsonBreakpointWorkspaceStore>();
        services.AddSingleton<IEditorAliasPreferenceStore, JsonEditorAliasPreferenceStore>();
        services.AddSingleton<IEditorAppearanceStore, JsonEditorAppearanceStore>();
        services.AddSingleton<IUserSnippetStore, JsonUserSnippetStore>();
        services.AddSingleton<ISnippetExchange, VsCodeSnippetExchange>();
        services.AddSingleton<IRunspaceProfileStore, JsonRunspaceProfileStore>();
        services.AddSingleton<IScriptLaunchProfileStore, JsonScriptLaunchProfileStore>();
        services.AddSingleton<IWorkspaceSessionStore, JsonWorkspaceSessionStore>();
        services.AddSingleton<IRecentWorkspaceStore, JsonRecentWorkspaceStore>();
        services.AddSingleton<ISavedCommandHistoryStore, JsonSavedCommandHistoryStore>();
        services.AddSingleton<IDebuggerWatchSetStore, JsonDebuggerWatchSetStore>();
        services.AddSingleton<IDebuggerWatchWorkspaceStore, JsonDebuggerWatchWorkspaceStore>();
        services.AddSingleton<IBreakpointSetStore, JsonBreakpointSetStore>();
        services.AddSingleton<IResultsSnapshotStore, JsonResultsSnapshotStore>();
        services.AddSingleton<IResultsLayoutStore, JsonResultsLayoutStore>();
        return services;
    }
}
