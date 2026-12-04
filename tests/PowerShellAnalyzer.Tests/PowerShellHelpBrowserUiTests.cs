using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Microsoft.Extensions.DependencyInjection;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Application.Services;

namespace PowerShellAnalyzer.Tests;

public sealed class PowerShellHelpBrowserUiTests
{
    [AvaloniaFact]
    public async Task EditorF1UsesModuleHelpUriAndDisplaysSampleOutputWithoutCopyingItIntoTheDraft()
    {
        var visited = new System.Collections.Concurrent.ConcurrentQueue<Uri>();
        var enrichment = new OnlineHelpEnrichmentService((uri, _) =>
        {
            visited.Enqueue(uri);
            return Task.FromResult(OnlineHelpEnrichmentServiceTests.RelayExamplesFixture);
        });
        await using var shell = await UiTestHost.LaunchMainWindowAsync(configureServices: services =>
            services.AddSingleton<IOnlineHelpEnrichmentService>(enrichment));
        var (window, vm) = (shell.Window, shell.ViewModel);
        window.Width = 1180;
        window.Height = 880;
        var workbench = window.FindControl<Grid>("CenterWorkbenchGrid")!;
        workbench.RowDefinitions[0].Height = new GridLength(5, GridUnitType.Star);
        workbench.RowDefinitions[2].Height = new GridLength(2, GridUnitType.Star);
        var runspace = vm.SelectedRunspace!;
        runspace.CommandText = $$"""
            New-Module -Name PsaRelayDocs -ScriptBlock {
                function Get-PsaRelayDocs {
                    [CmdletBinding(HelpUri = '{{OnlineHelpEnrichmentServiceTests.RelayReferenceUri}}')]
                    param([string] $Station)
                    throw 'Help must not execute this command.'
                }
                Export-ModuleMember -Function Get-PsaRelayDocs
            } | Import-Module
            """;
        await vm.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy);
        var execution = runspace.LatestExecutionRequestId;
        var transcript = runspace.TranscriptBlocks.ToArray();
        var original = vm.SelectedDocument!;
        original.Text = "Get-PsaRelayDocs -Station North";
        original.CaretOffset = 5;
        Assert.True(UiTestHost.FindRequiredDescendant<DocumentEditorView>(window).FocusEditor());
        window.KeyPress(Key.F1, RawInputModifiers.None, PhysicalKey.F1, null);
        window.KeyRelease(Key.F1, RawInputModifiers.None, PhysicalKey.F1, null);
        await UiTestHost.WaitForAsync(() => runspace.HelpContent is { CommandName: "Get-PsaRelayDocs", HasOnlineEnrichment: true });
        Assert.Equal("PsaRelayDocs", runspace.HelpContent!.ModuleName);
        Assert.Equal(OnlineHelpEnrichmentServiceTests.RelayReferenceUri, Assert.Single(visited).AbsoluteUri);

        var workspace = window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!;
        var scroll = workspace.FindControl<ScrollViewer>("HelpArticleScrollViewer")!;
        var examples = workspace.FindControl<StackPanel>("HelpExamplesSection")!;
        await UiTestHost.WaitForAsync(() => examples.IsEffectivelyVisible && examples.Bounds.Height > 0 &&
            examples.GetVisualDescendants().OfType<SelectableTextBlock>().Count(block => block.IsEffectivelyVisible) == 5);
        Assert.Equal(["Get-PsaRelayDocs -Station North", "Station  State\nNorth    Ready", "Get-PsaRelayDocs -Station South",
            "South    Standby", "Station: South"], examples.GetVisualDescendants().OfType<SelectableTextBlock>()
                .Where(block => block.IsEffectivelyVisible).Select(block => block.Text));
        var copy = FindAction("Copy PowerShell example");
        var draft = FindAction("Open PowerShell example as a draft");
        var sections = workspace.FindControl<Button>("HelpSectionsButton")!;
        Click(sections);
        var sectionMenu = Assert.IsType<MenuFlyout>(sections.Flyout);
        await UiTestHost.WaitForAsync(() => sectionMenu.IsOpen && sectionMenu.Items.OfType<MenuItem>()
            .Any(item => Equals(item.Header, "Examples") && item.Bounds.Width > 0 && item.IsEffectivelyVisible));
        Click(Assert.Single(sectionMenu.Items.OfType<MenuItem>(), item => Equals(item.Header, "Examples")));
        await UiTestHost.WaitForAsync(() => copy.TranslatePoint(new Rect(copy.Bounds.Size).Center, scroll) is { } p &&
            p.Y >= 0 && p.Y < 80 && !sectionMenu.IsOpen);
        var southOutput = Assert.Single(examples.GetVisualDescendants().OfType<SelectableTextBlock>(), block =>
            block.IsEffectivelyVisible && block.Text == "South    Standby");
        Assert.InRange(southOutput.TranslatePoint(new Rect(southOutput.Bounds.Size).BottomLeft, scroll)!.Value.Y, 0, scroll.Viewport.Height);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "powershell-help-ordered-examples.png", shell.ContentRoot)));
        Click(copy);
        Assert.Equal(OnlineHelpEnrichmentServiceTests.RelayPowerShell, await window.Clipboard!.TryGetTextAsync());
        Click(draft);
        await UiTestHost.WaitForAsync(() => !ReferenceEquals(vm.SelectedDocument, original) &&
            vm.SelectedDocument?.Text == OnlineHelpEnrichmentServiceTests.RelayPowerShell);
        Assert.Equal("Get-PsaRelayDocs -Station North", original.Text);
        Assert.Equal(execution, runspace.LatestExecutionRequestId);
        Assert.Equal(transcript, runspace.TranscriptBlocks);

        Button FindAction(string name) => Assert.Single(examples.GetVisualDescendants().OfType<Button>(),
            button => button.IsEffectivelyVisible && AutomationProperties.GetName(button) == name);

        void Click(Control control)
        {
            var host = TopLevel.GetTopLevel(control)!;
            var point = control.TranslatePoint(new Rect(control.Bounds.Size).Center, host)!.Value;
            host.MouseDown(point, MouseButton.Left);
            host.MouseUp(point, MouseButton.Left);
        }
    }

    [AvaloniaFact]
    public async Task SectionsAndRelatedLinksRestoreTheArticleAndExampleHandoffNeverRunsIt()
    {
        var enrichment = new OnlineHelpEnrichmentService((_, _) => Task.FromResult(string.Empty));
        await using var shell = await UiTestHost.LaunchMainWindowAsync(configureServices: services =>
            services.AddSingleton<IOnlineHelpEnrichmentService>(enrichment));
        var (window, vm) = (shell.Window, shell.ViewModel);
        window.Width = 1150;
        window.Height = 780;
        var runspace = Assert.Single(vm.Runspaces);
        var document = vm.SelectedDocument!;
        document.Text = "# Keep my working buffer";
        runspace.CommandText = """
            function Get-PsaRelayHelp {
                <#
                .SYNOPSIS
                Finds a relay in a survey.
                .DESCRIPTION
                The relay reference documents lookup by name, location and duty. Each result has a unique station and a status that can be inspected before acting on it.

                Use the station name to select an exact relay. The documented pipeline example keeps the name and state.

                This fixture gives the Help article enough structured text to scroll from syntax and parameters to examples and related topics.
                .PARAMETER Station
                The exact name of the station to look up.
                .PARAMETER State
                Filters the documented result by state.
                .EXAMPLE
                Get-PsaRelayHelp -Station 'North Pier' |
                    Select-Object Station, State

                Review the relay status before taking any action.
                .LINK
                Get-PsaRelayFollowUp
                .LINK
                https://learn.microsoft.com/powershell/
                #>
                param([string]$Station, [string]$State)
                throw 'The example must not run.'
            }
            function Get-PsaRelayFollowUp {
                <#
                .SYNOPSIS
                Explains how to follow up a relay survey.
                #>
                throw 'Help must not run this function either.'
            }
            """;
        await vm.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy);
        var execution = runspace.LatestExecutionRequestId;
        var transcript = runspace.TranscriptBlocks.ToArray();
        runspace.CommandText = "Write-Output 'my REPL draft'";
        await vm.LoadHelpForQueryAsync("Get-PsaRelayHelp");
        var article = Assert.IsType<HelpContent>(runspace.HelpContent);
        var example = Assert.Single(article.Examples);
        Assert.Contains("Select-Object Station, State", example.Code, StringComparison.Ordinal);
        var workspace = window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!;
        var scroll = workspace.FindControl<ScrollViewer>("HelpArticleScrollViewer")!;
        var sectionButton = workspace.FindControl<Button>("HelpSectionsButton")!;
        Assert.Equal("Jump to help section", AutomationProperties.GetName(sectionButton));
        await UiTestHost.WaitForAsync(() => scroll.Extent.Height > scroll.Viewport.Height + 100 && sectionButton.IsEffectivelyEnabled);

        await JumpAsync("Examples");
        var copy = await ActionAsync("Copy PowerShell example");
        var open = await ActionAsync("Open PowerShell example as a draft");
        var clipboard = Assert.IsAssignableFrom<IClipboard>(window.Clipboard);
        await clipboard.SetTextAsync("before");
        Click(copy);
        Assert.Equal(example.Code, await clipboard.TryGetTextAsync());
        Assert.Same(document, vm.SelectedDocument);
        Click(open);
        await UiTestHost.WaitForAsync(() => vm.SelectedDocument is { SourcePath: null } draft &&
            !ReferenceEquals(document, draft) && draft.Text == example.Code);
        Assert.Equal("# Keep my working buffer", document.Text);
        Assert.Equal(execution, runspace.LatestExecutionRequestId);
        Assert.Equal(transcript, runspace.TranscriptBlocks);
        Assert.Equal("Write-Output 'my REPL draft'", runspace.CommandText);
        Assert.Same(article, runspace.HelpContent);
        await UiTestHost.WaitForAsync(() => window.FindControl<DocumentAreaView>("DocumentArea")!.ActiveEditorHasFocus());
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "help-example-handoff.png", shell.ContentRoot)));

        await JumpAsync("Related Links");
        var jumpOffset = scroll.Offset.Y;
        window.MouseWheel(scroll.TranslatePoint(new Rect(scroll.Bounds.Size).Center, window)!.Value, new Vector(0, 0.5));
        await UiTestHost.WaitForAsync(() => scroll.Offset.Y < jumpOffset && scroll.Offset.Y > 100);
        var link = await ActionAsync("Open PowerShell help for Get-PsaRelayFollowUp");
        var bookmark = scroll.Offset.Y;
        Assert.True(bookmark > 100);
        Click(link);
        await UiTestHost.WaitForAsync(() => runspace.HelpContent?.CommandName == "Get-PsaRelayFollowUp" && scroll.Offset.Y < 1);
        var back = workspace.FindControl<Button>("HelpBackButton")!;
        var forward = workspace.FindControl<Button>("HelpForwardButton")!;
        Click(back);
        await UiTestHost.WaitForAsync(() => ReferenceEquals(runspace.HelpContent, article) && Math.Abs(scroll.Offset.Y - bookmark) <= 1);
        Click(forward);
        await UiTestHost.WaitForAsync(() => runspace.HelpContent?.CommandName == "Get-PsaRelayFollowUp" && scroll.Offset.Y < 1);
        Click(back);
        await UiTestHost.WaitForAsync(() => Math.Abs(scroll.Offset.Y - bookmark) <= 1);

        await vm.NewRunspaceCommand.ExecuteAsync(null);
        var peer = vm.SelectedRunspace!;
        peer.SelectedWorkspaceTab = RunspaceWorkspaceTab.Help;
        await clipboard.SetTextAsync("peer clipboard");
        copy.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal("peer clipboard", await clipboard.TryGetTextAsync());
        Assert.Null(peer.HelpContent);
        vm.SelectedRunspace = runspace;
        await UiTestHost.WaitForAsync(() => ReferenceEquals(runspace.HelpContent, article) && Math.Abs(scroll.Offset.Y - bookmark) <= 1);

        async Task JumpAsync(string title)
        {
            Click(sectionButton);
            var flyout = Assert.IsType<MenuFlyout>(sectionButton.Flyout);
            try
            {
                await UiTestHost.WaitForAsync(() => flyout.IsOpen && flyout.Items.OfType<MenuItem>()
                    .Any(item => Equals(item.Header, title) && item.Bounds.Width > 0 && item.IsEffectivelyVisible));
            }
            catch (TimeoutException error)
            {
                await UiTestHost.CaptureAsync(window, "help-sections-diagnostic.png", shell.ContentRoot);
                var items = string.Join(", ", flyout.Items.OfType<MenuItem>().Select(item => $"{item.Header}: {item.Bounds}"));
                throw new InvalidOperationException($"The section '{title}' was not visible. " +
                    $"Button {sectionButton.Bounds}, menu open={flyout.IsOpen}; items: {items}", error);
            }
            var entry = Assert.Single(flyout.Items.OfType<MenuItem>(), item => Equals(item.Header, title));
            if (title == "Examples")
                Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "powershell-help-sections.png", shell.ContentRoot)));
            Click(entry);
            await UiTestHost.WaitForAsync(() => !flyout.IsOpen && scroll.Offset.Y > 0);
        }

        async Task<Button> ActionAsync(string accessibleName)
        {
            Button? found = null;
            await UiTestHost.WaitForAsync(() => (found = workspace.GetVisualDescendants().OfType<Button>().FirstOrDefault(button =>
                button is { IsEffectivelyVisible: true, Bounds.Width: > 0 } && AutomationProperties.GetName(button) == accessibleName &&
                button.TranslatePoint(new Rect(button.Bounds.Size).Center, scroll) is { } p &&
                p.Y >= 0 && p.Y < scroll.Viewport.Height)) is not null);
            return found!;
        }

        static void Click(Control control)
        {
            var host = TopLevel.GetTopLevel(control)!;
            var point = control.TranslatePoint(new Rect(control.Bounds.Size).Center, host)!.Value;
            host.MouseDown(point, MouseButton.Left);
            host.MouseUp(point, MouseButton.Left);
        }
    }

    [AvaloniaFact]
    public async Task FilterOpenAndHistoryWorkInTheNativeHelpPaneWithoutChangingAnotherRunspace()
    {
        var fetches = 0;
        var enrichment = new OnlineHelpEnrichmentService((uri, _) =>
        {
            if (uri.AbsolutePath.EndsWith("/about_profiles", StringComparison.OrdinalIgnoreCase))
            {
                Interlocked.Increment(ref fetches);
                return Task.FromResult(OnlineHelpEnrichmentServiceTests.ConceptFixture);
            }
            return Task.FromResult(string.Empty);
        });
        await using var shell = await UiTestHost.LaunchMainWindowAsync(configureServices: services =>
            services.AddSingleton<IOnlineHelpEnrichmentService>(enrichment));
        var (window, vm) = (shell.Window, shell.ViewModel);
        window.Width = 1050;
        window.Height = 790;
        var workbench = window.FindControl<Grid>("CenterWorkbenchGrid")!;
        workbench.RowDefinitions[0].Height = new GridLength(3, GridUnitType.Star);
        workbench.RowDefinitions[2].Height = new GridLength(2, GridUnitType.Star);
        var original = vm.SelectedRunspace!;
        var workspace = window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!;
        await vm.LoadHelpForQueryAsync("Get-Process");
        Assert.Equal("Get-Process", original.HelpContent?.CommandName);

        var browse = workspace.FindControl<Button>("HelpTopicsButton")!;
        var list = workspace.FindControl<ListBox>("HelpTopicsList")!;
        var filter = workspace.FindControl<TextBox>("HelpTopicsFilterBox")!;
        var back = workspace.FindControl<Button>("HelpBackButton")!;
        var forward = workspace.FindControl<Button>("HelpForwardButton")!;
        var concepts = workspace.FindControl<ItemsControl>("ConceptHelpSections")!;
        Assert.False(back.IsEnabled);
        Click(browse);
        await UiTestHost.WaitForAsync(() => filter.IsFocused && original.HelpBrowser.Rows.Count > 10);
        Press(Key.Escape, PhysicalKey.Escape);
        await UiTestHost.WaitForAsync(() => !original.HelpBrowser.IsOpen && browse.IsFocused);
        Assert.Equal("Get-Process", original.HelpContent?.CommandName);
        Click(browse);
        await UiTestHost.WaitForAsync(() => filter.IsFocused);
        filter.Text = "about_";
        await UiTestHost.WaitForAsync(() => list.ItemCount > 10 && original.HelpBrowser.Rows.All(row => row.IsConcept));
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "powershell-help-topics.png", shell.ContentRoot)));
        window.Width = 780;
        await UiTestHost.WaitForAsync(() => Grid.GetRow(filter) == 1 && filter.Bounds.Width >= 120);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "powershell-help-topics-compact.png", shell.ContentRoot)));
        window.Width = 1050;
        await UiTestHost.WaitForAsync(() => Grid.GetRow(filter) == 0);
        filter.Text = "profiles";
        await UiTestHost.WaitForAsync(() => original.HelpBrowser.SelectedTopic?.Name == "about_Profiles" && list.ItemCount == 1);
        Press(Key.Down, PhysicalKey.ArrowDown);
        await UiTestHost.WaitForAsync(() => list.IsKeyboardFocusWithin);
        Press(Key.Enter, PhysicalKey.Enter);
        try
        {
            await UiTestHost.WaitForAsync(() => concepts.IsEffectivelyVisible && original.HelpContent is { HasOnlineEnrichment: true });
        }
        catch (TimeoutException error)
        {
            throw new InvalidOperationException($"Help did not render the concept: {original.HelpStatusText}; " +
                $"query={original.HelpQuery}; browsing={original.HelpBrowser.IsOpen}; fetches={fetches}; local={original.HelpContent?.CommandName}", error);
        }
        Assert.Equal("about_Profiles", original.HelpContent?.CommandName);
        Assert.Contains(concepts.GetVisualDescendants().OfType<SelectableTextBlock>(), block =>
            block.IsEffectivelyVisible && block.Text?.Contains("Test-Path -LiteralPath $PROFILE", StringComparison.Ordinal) == true);
        window.MouseMove(new Point(140, 690));
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "powershell-help-online-profile.png", shell.ContentRoot)));
        Button? conceptCopy = null;
        await UiTestHost.WaitForAsync(() => (conceptCopy = concepts.GetVisualDescendants().OfType<Button>().FirstOrDefault(button =>
            button is { IsEffectivelyVisible: true, Bounds.Width: > 0 } &&
            AutomationProperties.GetName(button) == "Copy PowerShell help code")) is not null);
        var codeButton = Assert.IsType<Button>(conceptCopy);
        var conceptScroll = workspace.FindControl<ScrollViewer>("HelpArticleScrollViewer")!;
        codeButton.BringIntoView();
        await UiTestHost.WaitForAsync(() => codeButton.TranslatePoint(new Rect(codeButton.Bounds.Size).Center, conceptScroll) is { } p &&
            p.Y >= 0 && p.Y < conceptScroll.Viewport.Height);
        Click(codeButton);
        Assert.Equal("$PROFILE\nTest-Path -LiteralPath $PROFILE", await window.Clipboard!.TryGetTextAsync());

        Click(back);
        await UiTestHost.WaitForAsync(() => original.HelpContent?.CommandName == "Get-Process" && forward.IsEnabled);
        Click(forward);
        await UiTestHost.WaitForAsync(() => original.HelpContent?.CommandName == "about_Profiles" && !forward.IsEnabled);
        Assert.Equal(1, Volatile.Read(ref fetches));
        Click(back);
        var query = workspace.FindControl<TextBox>("HelpQueryBox")!;
        query.Text = "Get-Location";
        Assert.True(query.Focus());
        Press(Key.Enter, PhysicalKey.Enter);
        await UiTestHost.WaitForAsync(() => original.HelpContent?.CommandName == "Get-Location");
        Assert.False(forward.IsEnabled);

        await vm.NewRunspaceCommand.ExecuteAsync(null);
        var peer = vm.SelectedRunspace!;
        Assert.NotSame(original, peer);
        Assert.False(peer.HelpBrowser.CanGoBack);
        await vm.ToggleHelpTopicsCommand.ExecuteAsync(null);
        Assert.Empty(peer.HelpBrowser.Filter);
        Assert.True(peer.HelpBrowser.IsOpen);
        Assert.Equal("profiles", original.HelpBrowser.Filter);
        vm.SelectedRunspace = original;
        Assert.Equal("Get-Location", original.HelpContent?.CommandName);
        Assert.True(original.HelpBrowser.CanGoBack);

        void Press(Key key, PhysicalKey physical)
        {
            window.KeyPress(key, RawInputModifiers.None, physical, null);
            window.KeyRelease(key, RawInputModifiers.None, physical, null);
        }

        void Click(Control control)
        {
            var point = control.TranslatePoint(control.Bounds.Center - control.Bounds.Position, window)!.Value;
            window.MouseDown(point, MouseButton.Left);
            window.MouseUp(point, MouseButton.Left);
        }
    }
}
