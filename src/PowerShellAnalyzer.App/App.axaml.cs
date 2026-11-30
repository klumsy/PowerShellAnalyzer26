using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Microsoft.Extensions.DependencyInjection;
using System;
using System.IO;
using Avalonia.Markup.Xaml;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.App;

public partial class App : Avalonia.Application
{
    public static IServiceProvider? Services { get; set; }

    public static string ContentRoot { get; set; } = Directory.GetCurrentDirectory();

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

            var viewModel = ActivatorUtilities.CreateInstance<MainWindowViewModel>(Services, ContentRoot);

            desktop.MainWindow = new MainWindow
            {
                DataContext = viewModel,
            };
        }

        base.OnFrameworkInitializationCompleted();
    }
}
