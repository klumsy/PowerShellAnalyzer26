using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using Microsoft.Extensions.DependencyInjection;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Services;

namespace PowerShellAnalyzer.Tests;

public sealed class PowerShellHelpBrowserUiTests
{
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
