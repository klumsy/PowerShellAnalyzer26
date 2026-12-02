using Microsoft.Extensions.DependencyInjection;
using PowerShellAnalyzer.Application.Abstractions;

namespace PowerShellAnalyzer.PowerShell;

public static class PowerShellServiceCollectionExtensions
{
    public static IServiceCollection AddPowerShellAnalyzerPowerShell(this IServiceCollection services)
    {
        services.AddSingleton<IPowerShellSessionManager, PowerShellSessionManager>();
        services.AddSingleton<IOwnedScriptDebugLauncher, OwnedScriptDebugLauncher>();
        services.AddSingleton<IScriptParseService, PowerShellScriptParseService>();
        services.AddSingleton<IWorkspaceRuleAnalyzer, PowerShellWorkspaceRuleAnalyzer>();
        services.AddSingleton<IWorkspaceSymbolParser, WorkspaceSymbolParser>();
        services.AddSingleton<IRegionExecutionService, RegionExecutionService>();
        services.AddSingleton<IParagraphExecutionService, ParagraphExecutionService>();
        services.AddSingleton<IFunctionHelpScaffoldService, PowerShellFunctionHelpScaffoldService>();
        return services;
    }
}
