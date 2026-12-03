using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Headless;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Infrastructure;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

internal static class UiTestHost
{
    public static async Task<UiShellHandle> LaunchMainWindowAsync(
        string? artifactRoot = null, Action<IServiceCollection>? configureServices = null,
        IWorkspacePathPicker? workspacePicker = null, IWorkspaceDocumentDialog? workspaceDocumentDialog = null,
        IClassicDesktopStyleApplicationLifetime? desktopLifetime = null, bool persistBreakpoints = false,
        WorkspaceSessionPersistence workspaceSessionPersistence = WorkspaceSessionPersistence.Disabled,
        Action<MainWindow>? onShown = null, bool waitForInitialRunspace = true)
    {
        var contentRoot = TestPaths.FindRepoRoot();
        var host = Host.CreateDefaultBuilder()
            .ConfigureServices(services =>
            {
                services.AddPowerShellAnalyzerApplication();
                services.AddPowerShellAnalyzerInfrastructure(contentRoot);
                services.AddPowerShellAnalyzerPowerShell();
                if (artifactRoot is null)
                {
                    // Ordinary UI fixtures share the artifact directory, not user preferences.
                    services.AddSingleton<IEditorAliasPreferenceStore>(new TransientEditorAliasPreferenceStore());
                    services.AddSingleton<IEditorAppearanceStore>(new TransientEditorAppearanceStore());
                }
                configureServices?.Invoke(services);
            })
            .Build();

        await host.StartAsync();

        PowerShellAnalyzer.App.App.Services = host.Services;
        var viewModel = ActivatorUtilities.CreateInstance<MainWindowViewModel>(
            host.Services, artifactRoot ?? Path.Combine(contentRoot, "Agentworking"), persistBreakpoints, workspaceSessionPersistence);
        var window = new MainWindow(workspacePicker, workspaceDocumentDialog) { DesktopLifetime = desktopLifetime };
        window.Width = 1440;
        window.Height = 960;
        window.DataContext = viewModel;

        window.Show();
        onShown?.Invoke(window);

        if (waitForInitialRunspace)
            await WaitForAsync(() =>
                viewModel.Runspaces.Count > 0 &&
                viewModel.SelectedRunspace is not null &&
                viewModel.Documents.Count > 0 &&
                viewModel.SelectedDocument is not null);

        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Render);
        return new UiShellHandle(host, window, viewModel, contentRoot);
    }

    public static async Task<string> CaptureAsync(TopLevel topLevel, string fileName, string contentRoot)
    {
        var snapshotDirectory = Path.Combine(contentRoot, "Agentworking", "UiSnapshots");
        Directory.CreateDirectory(snapshotDirectory);

        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Render);
        using var bitmap = await Dispatcher.UIThread.InvokeAsync(() => topLevel.CaptureRenderedFrame());
        ArgumentNullException.ThrowIfNull(bitmap);

        var path = Path.Combine(snapshotDirectory, fileName);
        await using var stream = File.Create(path);
        bitmap.Save(stream, PngBitmapEncoderOptions.Default);
        return path;
    }

    public static async Task WaitForAsync(Func<bool> predicate, int timeoutMs = 8000)
    {
        var stopwatch = Stopwatch.StartNew();
        while (stopwatch.ElapsedMilliseconds < timeoutMs)
        {
            var matched = await Dispatcher.UIThread.InvokeAsync(predicate);
            if (matched)
            {
                return;
            }

            await Task.Delay(50);
        }

        throw new TimeoutException("Timed out waiting for the UI condition.");
    }

    public static T FindRequiredDescendant<T>(Visual root) where T : Visual
    {
        return root.GetVisualDescendants().OfType<T>().FirstOrDefault()
            ?? throw new InvalidOperationException($"Unable to locate descendant of type {typeof(T).Name}.");
    }

    public static T FindRequiredDescendant<T>(Visual root, string name) where T : Visual
    {
        return root.GetVisualDescendants()
            .OfType<T>()
            .FirstOrDefault(visual => string.Equals((visual as Control)?.Name, name, StringComparison.Ordinal))
            ?? throw new InvalidOperationException($"Unable to locate descendant of type {typeof(T).Name} named '{name}'.");
    }

    private sealed class TransientEditorAliasPreferenceStore : IEditorAliasPreferenceStore
    {
        public Task<bool> LoadAsync(string profileRoot, CancellationToken cancellationToken) => Task.FromResult(false);
        public Task SaveAsync(string profileRoot, bool autoExpandAliases, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class TransientEditorAppearanceStore : IEditorAppearanceStore
    {
        public Task<EditorAppearance> LoadAsync(string profileRoot, CancellationToken cancellationToken) =>
            Task.FromResult(EditorAppearance.Default);
        public Task SaveAsync(string profileRoot, EditorAppearance appearance, CancellationToken cancellationToken) =>
            Task.CompletedTask;
    }
}

internal sealed class UiShellHandle(
    IHost host,
    MainWindow window,
    MainWindowViewModel viewModel,
    string contentRoot) : IAsyncDisposable
{
    public IHost Host { get; } = host;

    public MainWindow Window { get; } = window;

    public MainWindowViewModel ViewModel { get; } = viewModel;

    public string ContentRoot { get; } = contentRoot;

    public async ValueTask DisposeAsync()
    {
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            if (Window.IsVisible)
            {
                // Test cleanup must not prompt for unrelated unsaved fixtures.
                Window.DataContext = null;
                Window.Close();
            }
        });

        await ViewModel.DisposeAsync();
        await Host.StopAsync();
        Host.Dispose();
    }
}
