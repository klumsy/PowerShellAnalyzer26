using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Microsoft.Extensions.DependencyInjection;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Tests;

public sealed class ContextHelpUiTests
{
    [AvaloniaFact]
    public async Task EditorAndCommandEntryResolveArgumentsAgainstTheirOwningCommand()
    {
        await using var shell = await LaunchAsync(new PassthroughEnrichment());
        var vm = shell.ViewModel;
        var runspace = vm.SelectedRunspace!;
        var editor = UiTestHost.FindRequiredDescendant<DocumentEditorView>(shell.Window);
        vm.SelectedDocument!.Text = "Get-Process | Microsoft.PowerShell.Utility\\Select-Object -First 1";
        vm.SelectedDocument.CaretOffset = vm.SelectedDocument.Text.IndexOf("First", StringComparison.Ordinal) + 2;
        Assert.True(editor.FocusEditor());
        PressF1(shell.Window);
        await UiTestHost.WaitForAsync(() => runspace.HelpContent?.CommandName == "Select-Object");
        Assert.Equal("Microsoft.PowerShell.Utility\\Select-Object", runspace.HelpQuery);
        Assert.Equal(RunspaceWorkspaceTab.Help, runspace.SelectedWorkspaceTab);

        var workspace = shell.Window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!;
        var command = workspace.FindControl<TextBox>("CommandBox")!;
        command.Text = "Get-Location -PSProvider FileSystem";
        command.CaretIndex = 29;
        Assert.True(workspace.FocusCommandEntry());
        PressF1(shell.Window);
        await UiTestHost.WaitForAsync(() => runspace.HelpContent?.CommandName == "Get-Location");
        Assert.Equal("Get-Location -PSProvider FileSystem", runspace.CommandText);
    }

    [AvaloniaFact]
    public async Task SameHelpNameFollowsTheRunspaceAndResolvesRedefinitions()
    {
        await using var shell = await LaunchAsync(new PassthroughEnrichment());
        var vm = shell.ViewModel;
        var first = vm.SelectedRunspace!;
        await DefineTopicAsync(vm, first, "First runspace documentation.");
        await vm.LoadHelpForQueryAsync("Get-PSATopic");
        Assert.Equal("First runspace documentation.", first.HelpContent?.Synopsis);

        await vm.NewRunspaceCommand.ExecuteAsync(null);
        var second = vm.SelectedRunspace!;
        await DefineTopicAsync(vm, second, "Second runspace documentation.");
        await vm.LoadHelpForQueryAsync("Get-PSATopic");
        Assert.Equal("Second runspace documentation.", second.HelpContent?.Synopsis);

        vm.SelectedRunspace = first;
        await DefineTopicAsync(vm, first, "Updated first runspace documentation.");
        await vm.LoadHelpForQueryAsync("Get-PSATopic");
        Assert.Equal("Updated first runspace documentation.", first.HelpContent?.Synopsis);
        Assert.Equal("Second runspace documentation.", second.HelpContent?.Synopsis);
    }

    [AvaloniaFact]
    public async Task LateHelpCannotReplaceANewerTopicOrAnotherRunspacesStatus()
    {
        var delayed = new DelayedEnrichment();
        await using var shell = await LaunchAsync(delayed);
        var vm = shell.ViewModel;
        var original = vm.SelectedRunspace!;
        var firstLoad = vm.LoadHelpForQueryAsync("Get-Process");
        await delayed.Started.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.Equal("Get-Process", original.HelpContent?.CommandName);
        Assert.False(original.HelpContent?.HasOnlineEnrichment);

        await vm.LoadHelpForQueryAsync("Get-Location");
        Assert.Equal("Get-Location", original.HelpContent?.CommandName);
        Assert.True(delayed.FirstToken.IsCancellationRequested);
        await vm.NewRunspaceCommand.ExecuteAsync(null);
        var foreground = vm.SelectedRunspace!;
        await vm.LoadHelpForQueryAsync("Get-Date");
        var foregroundStatus = vm.StatusText;

        delayed.Release.SetResult();
        await firstLoad.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.Equal("Get-Location", original.HelpContent?.CommandName);
        Assert.Equal("Get-Date", foreground.HelpContent?.CommandName);
        Assert.Equal(foregroundStatus, vm.StatusText);
        Assert.Same(foreground, vm.SelectedRunspace);
    }

    [AvaloniaFact]
    public async Task HelpDoesNotWaitForAStoppedDebugPipeline()
    {
        await using var shell = await LaunchAsync(new PassthroughEnrichment());
        var vm = shell.ViewModel;
        var runspace = vm.SelectedRunspace!;
        vm.SelectedDocument!.Text = "Get-Location\nGet-Date";
        await vm.StepIntoCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => runspace.IsDebuggerStopped);

        await vm.LoadHelpForQueryAsync("Get-Location").WaitAsync(TimeSpan.FromSeconds(1), TestContext.Current.CancellationToken);
        Assert.Contains("Resume or stop debugging", runspace.HelpStatusText);
        Assert.True(runspace.IsDebuggerStopped);
        Assert.Null(runspace.HelpContent);
        await vm.StopCommand.ExecuteAsync(null);
    }

    private static Task<UiShellHandle> LaunchAsync(IOnlineHelpEnrichmentService service) =>
        UiTestHost.LaunchMainWindowAsync(configureServices: services => services.AddSingleton(service));

    private static async Task DefineTopicAsync(MainWindowViewModel vm, RunspaceTabViewModel runspace, string synopsis)
    {
        runspace.CommandText = $"function Get-PSATopic {{ <#\n.SYNOPSIS\n{synopsis}\n#> 'report' }}";
        await vm.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy);
    }

    private static void PressF1(Window window)
    {
        window.KeyPress(Key.F1, RawInputModifiers.None, PhysicalKey.F1, null);
        window.KeyRelease(Key.F1, RawInputModifiers.None, PhysicalKey.F1, null);
    }

    private sealed class PassthroughEnrichment : IOnlineHelpEnrichmentService
    {
        public Task<HelpContent> EnrichAsync(HelpContent localHelp, CancellationToken cancellationToken = default) =>
            Task.FromResult(localHelp);
    }

    private sealed class DelayedEnrichment : IOnlineHelpEnrichmentService
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public CancellationToken FirstToken { get; private set; }

        public async Task<HelpContent> EnrichAsync(HelpContent localHelp, CancellationToken cancellationToken = default)
        {
            if (localHelp.CommandName == "Get-Process")
            {
                FirstToken = cancellationToken;
                Started.SetResult();
                await Release.Task;
            }

            return localHelp;
        }
    }
}
