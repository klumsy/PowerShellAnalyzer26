using Avalonia;
using Avalonia.WebView.Desktop;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using PowerShellAnalyzer.Application;
using PowerShellAnalyzer.Infrastructure;
using PowerShellAnalyzer.PowerShell;
using System;
using System.IO;

namespace PowerShellAnalyzer.App;

sealed class Program
{
    // Initialization code. Don't use any Avalonia, third-party APIs or any
    // SynchronizationContext-reliant code before AppMain is called: things aren't initialized
    // yet and stuff might break.
    [STAThread]
    public static void Main(string[] args)
    {
        var contentRoot = Directory.GetCurrentDirectory();

        using var host = Host.CreateDefaultBuilder(args)
            .ConfigureServices(services =>
            {
                services.AddPowerShellAnalyzerApplication();
                services.AddPowerShellAnalyzerInfrastructure(contentRoot);
                services.AddPowerShellAnalyzerPowerShell();
            })
            .Build();

        host.Start();
        App.Services = host.Services;
        App.ContentRoot = contentRoot;

        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    // Avalonia configuration, don't remove; also used by visual designer.
    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .UseDesktopWebView(false)
            .WithDeveloperTools()
            .WithInterFont()
            .LogToTrace();
}
