using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using AvaloniaEdit;
using Microsoft.Extensions.DependencyInjection;
using PowerShellAnalyzer.App;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Services;
using PowerShellAnalyzer.PowerShell;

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
    public async Task StartupKeepsTheEditorUsableWithoutShowingUnboundRunspaceTools()
    {
        var manager = new DelayedEngine();
        await using var shell = await UiTestHost.LaunchMainWindowAsync(
            configureServices: services => services.AddSingleton<IPowerShellSessionManager>(manager),
            waitForInitialRunspace: false);
        var (window, model) = (shell.Window, shell.ViewModel);
        window.Width = 790;
        window.Height = 560;
        var token = TestContext.Current.CancellationToken;
        try
        {
            await manager.Entered.Task.WaitAsync(TimeSpan.FromSeconds(6), token);
            Assert.Null(model.SelectedRunspace);
            var document = Assert.Single(model.Documents);
            var editorView = UiTestHost.FindRequiredDescendant<DocumentEditorView>(window);
            var editor = UiTestHost.FindRequiredDescendant<TextEditor>(editorView);
            Assert.True(editorView.FocusEditor());
            editor.SelectAll();
            const string draft = "# Field notes ready to edit";
            window.KeyTextInput(draft);
            Assert.Equal(draft, document.Text);
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "workbench-starting-runspace.png", shell.ContentRoot)));

            var workspace = UiTestHost.FindRequiredDescendant<RunspaceWorkspaceView>(window);
            var inspector = window.FindControl<InspectorToolView>("InspectorPropertiesView")!;
            Assert.False(workspace.FindControl<TextBox>("CommandBox")!.IsEffectivelyVisible);
            Assert.False(workspace.FindControl<TabControl>("ResultTabControl")!.IsEffectivelyVisible);
            Assert.False(inspector.FindControl<ComboBox>("InspectorTargetPicker")!.IsEffectivelyVisible);
            Assert.False(inspector.FindControl<TextBlock>("InspectorNoMatchingProperties")!.IsEffectivelyVisible);
            Assert.False(inspector.FindControl<TextBlock>("InspectorTreeMatchText")!.IsEffectivelyVisible);
            Assert.False(window.FindControl<ToggleButton>("InspectorDebuggerModeButton")!.IsEffectivelyEnabled);
            var loading = workspace.FindControl<Border>("RunspaceStartupState")!;
            Assert.True(loading.IsEffectivelyVisible);
            Assert.True(loading.Bounds.Height > 0);
            Assert.True(loading.TranslatePoint(default, window) is { } origin &&
                new Rect(window.ClientSize).Contains(new Rect(origin, loading.Bounds.Size)));
            Assert.True(inspector.FindControl<Border>("InspectorNoRunspaceState")!.IsEffectivelyVisible);
            Assert.False(workspace.FocusCommandEntry());
            Assert.True(editorView.IsEditorFocused);

            manager.Release.TrySetResult();
            await UiTestHost.WaitForAsync(() => model.SelectedRunspace is { IsBusy: false } &&
                workspace.FindControl<TextBox>("CommandBox")!.IsEffectivelyVisible);
            var runspace = model.SelectedRunspace!;
            Assert.False(loading.IsEffectivelyVisible);
            Assert.False(inspector.FindControl<Border>("InspectorNoRunspaceState")!.IsEffectivelyVisible);
            Assert.Equal(draft, document.Text);
            Assert.True(editorView.IsEditorFocused);
            Assert.True(workspace.FocusCommandEntry());
            runspace.CommandText = "[pscustomobject]@{ Route = 'Alder North'; Signal = 42 }";
            await model.RunCommandCommand.ExecuteAsync(null);
            await UiTestHost.WaitForAsync(() => runspace.InspectorEntries.Any(entry => entry.Name == "Signal" && entry.DisplayValue == "42"));
            Assert.True(inspector.FindControl<ComboBox>("InspectorTargetPicker")!.IsEffectivelyVisible);
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "workbench-runspace-ready.png", shell.ContentRoot)));
        }
        finally { manager.Release.TrySetResult(); }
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
        var workspace = UiTestHost.FindRequiredDescendant<RunspaceWorkspaceView>(shell.Window);
        Assert.False(workspace.FindControl<TextBlock>("RunspaceStartingHeading")!.IsEffectivelyVisible);
        Assert.True(workspace.FindControl<TextBlock>("RunspaceUnavailableHeading")!.IsEffectivelyVisible);
        Assert.False(workspace.FindControl<TextBox>("CommandBox")!.IsEffectivelyVisible);
    }

    private sealed class DelayedEngine : IPowerShellSessionManager
    {
        private readonly PowerShellSessionManager _inner = new(new ObjectInspectionService());
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<IPowerShellSession> CreateSessionAsync(string name, CancellationToken cancellationToken = default)
        {
            Entered.TrySetResult();
            await Release.Task.WaitAsync(cancellationToken);
            return await _inner.CreateSessionAsync(name, cancellationToken);
        }

        public ValueTask DisposeAsync() => _inner.DisposeAsync();
    }

    private sealed class MissingEngine : IPowerShellSessionManager
    {
        public Task<IPowerShellSession> CreateSessionAsync(string name, CancellationToken cancellationToken = default) =>
            Task.FromException<IPowerShellSession>(new FileNotFoundException("Engine missing.", "System.Management.Automation.dll"));

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
