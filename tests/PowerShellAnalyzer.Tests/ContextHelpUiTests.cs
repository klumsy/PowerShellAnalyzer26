using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Microsoft.Extensions.DependencyInjection;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Tests;

public sealed class ContextHelpUiTests
{
    [AvaloniaFact]
    public async Task F1ShowsAnUnsavedFunctionsHelpAndOpensOnlyExampleCodeAsADraft()
    {
        var enrichment = new CountingEnrichment();
        await using var shell = await LaunchAsync(enrichment);
        var (window, vm) = (shell.Window, shell.ViewModel);
        window.Width = 1260;
        window.Height = 860;
        vm.AutoParse = false;
        var runspace = vm.SelectedRunspace!;
        var original = vm.SelectedDocument!;
        var title = original.Title;
        var path = Path.Combine(shell.ContentRoot, "scripts", "63-Draft-Function-Help-Demo.ps1");
        var token = TestContext.Current.CancellationToken;
        original.Text = await File.ReadAllTextAsync(path, token);
        var originalText = original.Text;
        original.CaretOffset = original.Text.LastIndexOf("-Area", StringComparison.Ordinal) + 2;
        var editor = UiTestHost.FindRequiredDescendant<DocumentEditorView>(window);
        Assert.True(editor.FocusEditor());
        PressF1(window);
        var workspace = window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!;
        var articles = workspace.FindControl<StackPanel>("HelpArticleBody")!;
        var scroll = workspace.FindControl<ScrollViewer>("HelpArticleScrollViewer")!;
        var parameters = workspace.FindControl<ItemsControl>("HelpParameterItems")!;
        await UiTestHost.WaitForAsync(() => runspace.HelpContent?.SourceHelpFile == title && scroll.Offset.Y > 0 &&
            parameters.GetRealizedContainers().Any(card => card.DataContext is HelpParameter { Name: "Region" } &&
                card.TranslatePoint(default, articles) is { } location &&
                Math.Abs(scroll.Offset.Y - Math.Clamp(location.Y - 4, 0, scroll.Extent.Height - scroll.Viewport.Height)) <= 1));
        Assert.Equal(0, enrichment.Count);
        Assert.Equal(RunspaceWorkspaceTab.Help, runspace.SelectedWorkspaceTab);
        Assert.Contains(title, runspace.HelpHeaderDetailText);
        var first = runspace.HelpContent!.Examples[0];
        Assert.Equal("Get-RelaySummary -Region West", first.Code);
        var examples = workspace.FindControl<StackPanel>("HelpExamplesSection")!;
        await UiTestHost.WaitForAsync(() => examples.IsEffectivelyVisible && examples.Bounds.Height > 0);
        examples.BringIntoView();
        await UiTestHost.WaitForAsync(() => examples.GetVisualDescendants().OfType<SelectableTextBlock>().Any(text => text.Text == first.Code));
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "draft-function-help.png", shell.ContentRoot)));
        var open = Assert.Single(examples.GetVisualDescendants().OfType<Button>(), button =>
            ReferenceEquals(button.DataContext, first) && AutomationProperties.GetName(button) == "Open PowerShell example as a draft");
        open.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await UiTestHost.WaitForAsync(() => vm.SelectedDocument is { } draft && !ReferenceEquals(draft, original) && draft.Text == first.Code);
        Assert.Null(vm.SelectedDocument!.SourcePath);
        Assert.Equal(originalText, original.Text);
        Assert.DoesNotContain(runspace.TranscriptBlocks, block => block.HasCommandText);
    }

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
    public async Task EditorAndCommandBarJumpToExactParameterCardsWithoutExecutingTheCommand()
    {
        await using var shell = await LaunchAsync(new PassthroughEnrichment());
        var vm = shell.ViewModel;
        var runspace = vm.SelectedRunspace!;
        runspace.CommandText = """
            function Get-PsaRelayStatus {
                <#
                .SYNOPSIS
                Reads observations from the relay network.
                .DESCRIPTION
                Compares delivery and retry counts for a selected relay. Choose a region to narrow the observations before applying the report filters.
                .PARAMETER Channel
                Selects the transport channel that carried the observations.
                .PARAMETER Region
                Narrows the report to the selected region. Omitting this filter includes all regions in the local cache.
                .PARAMETER Window
                Limits observations to the last number of minutes. The value is relative to the time the report is opened.
                .EXAMPLE
                Get-PsaRelayStatus -Region West -Window 30
                Displays observations reported by west-region relays within the last half hour.
                .NOTES
                The cached observations are grouped by relay; separate observations from the same relay can appear in multiple channels.
                #>
                [CmdletBinding()]
                param([string] $Channel, [Alias('Area')] [string] $Region, [int] $Window)
                dynamicparam { $global:PsaHelpFixtureRan = $true }
                end { $global:PsaHelpFixtureRan = $true; throw 'The help lookup must not execute this command.' }
            }
            """;
        await vm.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy);
        vm.SelectedDocument!.Text = "# Inspect the report parameters with F1\n\n#region @1 Relay observations\nGet-PsaRelayStatus -Channel Push -Region West -Window 30\n#endregion";
        vm.SelectedDocument.CaretOffset = vm.SelectedDocument.Text.IndexOf("-Region", StringComparison.Ordinal) + 2;
        var editor = UiTestHost.FindRequiredDescendant<DocumentEditorView>(shell.Window);
        var workspace = shell.Window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!;
        var command = workspace.FindControl<TextBox>("CommandBox")!;
        var scroll = workspace.FindControl<ScrollViewer>("HelpArticleScrollViewer")!;
        var body = workspace.FindControl<StackPanel>("HelpArticleBody")!;
        var cards = workspace.FindControl<ItemsControl>("HelpParameterItems")!;

        Assert.True(editor.FocusEditor());
        PressF1(shell.Window);
        await UiTestHost.WaitForAsync(() => IsAnchored("Region"));
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(shell.Window, "powershell-help-parameter-f1.png", shell.ContentRoot)));

        command.Text = "Get-PsaRelayStatus -Channel Push";
        command.CaretIndex = command.Text.IndexOf("-Channel", StringComparison.Ordinal) + 2;
        Assert.True(workspace.FocusCommandEntry());
        PressF1(shell.Window);
        await UiTestHost.WaitForAsync(() => IsAnchored("Channel"));
        command.Text = "Get-PsaRelayStatus -aReA West";
        command.CaretIndex = command.Text.IndexOf("-aReA", StringComparison.Ordinal) + 2;
        Assert.True(workspace.FocusCommandEntry());
        PressF1(shell.Window);
        await UiTestHost.WaitForAsync(() => IsAnchored("Region"));
        Assert.Equal("Get-PsaRelayStatus -aReA West", runspace.CommandText);
        command.Text = "[bool]$global:PsaHelpFixtureRan";
        await vm.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy);
        Assert.Contains("False", runspace.TranscriptBlocks.Last().OutputTranscriptText);

        bool IsAnchored(string name)
        {
            var maximum = scroll.Extent.Height - scroll.Viewport.Height;
            return maximum > 0 && scroll.Offset.Y > 0 && cards.GetRealizedContainers().Any(card =>
                card.DataContext is HelpParameter parameter && parameter.Name == name &&
                card.TranslatePoint(default, body) is { } location &&
                Math.Abs(scroll.Offset.Y - Math.Clamp(location.Y - 4, 0, maximum)) <= 1);
        }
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

    private sealed class CountingEnrichment : IOnlineHelpEnrichmentService
    {
        public int Count { get; private set; }

        public Task<HelpContent> EnrichAsync(HelpContent localHelp, CancellationToken cancellationToken = default)
        {
            Count++;
            return Task.FromResult(localHelp);
        }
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
