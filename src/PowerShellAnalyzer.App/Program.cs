using Avalonia;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using PowerShellAnalyzer.Application;
using PowerShellAnalyzer.Infrastructure;
using PowerShellAnalyzer.PowerShell;
using System;
using System.Runtime.CompilerServices;

namespace PowerShellAnalyzer.App;

sealed class Program
{
    // Initialization code. Don't use any Avalonia, third-party APIs or any
    // SynchronizationContext-reliant code before AppMain is called: things aren't initialized
    // yet and stuff might break.
    [STAThread]
    public static int Main(string[] args)
    {
        var checkRuntime = args is ["--check-runtime"];
        try
        {
            if (checkRuntime)
                CheckRuntime();
            else
                RunDesktop(args);
            return 0;
        }
        catch (Exception error)
        {
            var message = StartupFailure.Describe(error, StartupFailure.CurrentPlatform);
            StartupFailure.Report(error, message, showDialog: !checkRuntime);
            return StartupFailure.ExitCode;
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void CheckRuntime()
    {
        string version;
        try { version = BundledRuntimeProbe.Run(); }
        catch (Exception error) { throw new RunspaceStartupException(error); }
        Console.WriteLine($"PowerShell Analyzer 2026: {System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription} and embedded PowerShell {version} passed the runtime check.");
    }

    // Keep the outer exception handler usable even if Avalonia or the host cannot be loaded.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void RunDesktop(string[] args)
    {
        var contentRoot = AppContext.BaseDirectory;

        using var host = Host.CreateDefaultBuilder(args)
            .UseContentRoot(contentRoot)
            .ConfigureServices(services =>
            {
                services.AddPowerShellAnalyzerApplication();
                services.AddPowerShellAnalyzerInfrastructure(contentRoot);
                services.AddPowerShellAnalyzerPowerShell();
            })
            .Build();

        host.Start();
        App.Services = host.Services;

        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    // Avalonia configuration, don't remove; also used by visual designer.
    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithDeveloperTools()
            .WithInterFont()
            .LogToTrace();
}
