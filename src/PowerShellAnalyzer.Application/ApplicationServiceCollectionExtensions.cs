using Microsoft.Extensions.DependencyInjection;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Services;

namespace PowerShellAnalyzer.Application;

public static class ApplicationServiceCollectionExtensions
{
    public static IServiceCollection AddPowerShellAnalyzerApplication(this IServiceCollection services)
    {
        services.AddSingleton<IChartProjectionService, ChartProjectionService>();
        services.AddSingleton<ICommandTextEditService, CommandTextEditService>();
        services.AddSingleton<IHelpContentCache, HelpContentCache>();
        services.AddSingleton<IHtmlPresentationService, HtmlPresentationService>();
        services.AddSingleton<IOnlineHelpEnrichmentService, OnlineHelpEnrichmentService>();
        services.AddSingleton<IObjectDisplayTextService, ObjectDisplayTextService>();
        services.AddSingleton<IObjectInspectionService, ObjectInspectionService>();
        services.AddSingleton<IResultTableProjectionService, ResultTableProjectionService>();
        services.AddSingleton<IRegionExecutionService, RegionExecutionService>();
        services.AddSingleton<ISessionProjectionService, SessionProjectionService>();
        services.AddSingleton<IXmlPresentationService, XmlPresentationService>();
        return services;
    }
}
