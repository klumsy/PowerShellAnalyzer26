using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Microsoft.Extensions.DependencyInjection;
using System;
using System.IO;
using Avalonia.Markup.Xaml;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App;

public partial class App : Avalonia.Application
{
    public static IServiceProvider? Services { get; set; }

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            if (Services is null)
            {
                throw new InvalidOperationException("Application services are not configured.");
            }

            var viewModel = ActivatorUtilities.CreateInstance<MainWindowViewModel>(
                Services, ResolveProfileRoot(Environment.GetEnvironmentVariable("PSA_PROFILE_ROOT")), true,
                WorkspaceSessionPersistence.Enabled);

            desktop.MainWindow = new MainWindow
            {
                DataContext = viewModel,
                DesktopLifetime = desktop,
            };
        }

        base.OnFrameworkInitializationCompleted();
    }

    internal static string ResolveProfileRoot(string? overridePath)
    {
        if (!string.IsNullOrWhiteSpace(overridePath))
        {
            if (!Path.IsPathFullyQualified(overridePath))
                throw new ArgumentException("PSA_PROFILE_ROOT must be an absolute path.", nameof(overridePath));
            return Path.GetFullPath(overridePath);
        }

        var localData = Environment.GetFolderPath(
            Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify);
        return string.IsNullOrWhiteSpace(localData)
            ? Directory.CreateTempSubdirectory("PowerShellAnalyzer26-").FullName
            : Path.Combine(localData, "PowerShellAnalyzer26");
    }
}
