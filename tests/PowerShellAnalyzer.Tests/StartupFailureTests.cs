using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Microsoft.Extensions.DependencyInjection;
using PowerShellAnalyzer.App;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Abstractions;

namespace PowerShellAnalyzer.Tests;

public sealed class StartupFailureTests
{
    [Theory]
    [InlineData("Windows", "Visual C++")]
    [InlineData("Linux", "Fontconfig")]
    [InlineData("MacOS", "Apple Silicon")]
    public void NativeDependencyFailureUsesPlatformInstructionsWithoutRequiringStandaloneRuntimes(string platform, string hint)
    {
        var cause = new TypeInitializationException("desktop", new DllNotFoundException("native component"));
        var message = StartupFailure.Describe(cause, Enum.Parse<StartupPlatform>(platform));
        Assert.Contains("native component", message.Headline, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(hint, message.Guidance);
        Assert.Contains("include .NET and PowerShell", message.Guidance);
        Assert.Contains("extract it completely", message.Guidance);
    }

    [Fact]
    public void ManagedPayloadAndWrongArchitectureHaveDifferentHeadlines()
    {
        Assert.Contains("processor", StartupFailure.Describe(new BadImageFormatException(), StartupPlatform.Windows).Headline);
        Assert.Contains("missing", StartupFailure.Describe(new FileNotFoundException(), StartupPlatform.MacOS).Headline);
        Assert.Contains("X11 display", StartupFailure.Describe(new InvalidOperationException("XOpenDisplay failed"), StartupPlatform.Linux).Headline);
    }

    [AvaloniaFact]
    public async Task EngineLoadFailureShowsRecoveryInstructionsWithoutClosingTheEditor()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync(
            configureServices: services => services.AddSingleton<IPowerShellSessionManager>(new MissingEngine()),
            waitForInitialRunspace: false);
        await UiTestHost.WaitForAsync(() => shell.Window.OwnedWindows.OfType<StartupFailureWindow>().Any());
        var alert = Assert.Single(shell.Window.OwnedWindows.OfType<StartupFailureWindow>());
        var headline = alert.FindControl<TextBlock>("StartupHeadline")!;
        var instructions = alert.FindControl<SelectableTextBlock>("StartupInstructions")!;
        Assert.Contains("embedded PowerShell", headline.Text);
        Assert.Contains("will not repair", instructions.Text);
        Assert.Contains("extract it completely", instructions.Text);
        Assert.Contains("embedded PowerShell", shell.ViewModel.StatusText);
        Assert.Empty(shell.ViewModel.Runspaces);
        Assert.NotNull(shell.ViewModel.SelectedDocument);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(alert, "startup-embedded-engine-error.png", shell.ContentRoot)));
        alert.Close();
        Assert.True(shell.Window.IsVisible);
        Assert.Contains("embedded PowerShell", shell.ViewModel.StatusText);
    }

    private sealed class MissingEngine : IPowerShellSessionManager
    {
        public Task<IPowerShellSession> CreateSessionAsync(string name, CancellationToken cancellationToken = default) =>
            Task.FromException<IPowerShellSession>(new FileNotFoundException("Engine missing.", "System.Management.Automation.dll"));

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
