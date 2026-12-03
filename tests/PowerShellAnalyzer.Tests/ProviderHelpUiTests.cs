using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Microsoft.Extensions.DependencyInjection;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Application.Services;

namespace PowerShellAnalyzer.Tests;

public sealed class ProviderHelpUiTests
{
    [AvaloniaFact]
    public async Task F1AndTopicsOpenTheOwningProvidersWithoutExecutingOrChangingTheDraft()
    {
        var enrichment = new OnlineHelpEnrichmentService((uri, _) => Task.FromResult(
            uri.AbsolutePath.EndsWith("/about_environment_provider", StringComparison.Ordinal) ? ProviderHelpTests.EnvironmentArticle : string.Empty));
        await using var shell = await UiTestHost.LaunchMainWindowAsync(configureServices: services =>
            services.AddSingleton<IOnlineHelpEnrichmentService>(enrichment));
        var (window, vm) = (shell.Window, shell.ViewModel);
        var owner = vm.SelectedRunspace!;
        window.Width = 1180;
        window.Height = 840;
        owner.SelectedWorkspaceTab = RunspaceWorkspaceTab.ProviderExplorer;
        await vm.RefreshProvidersCommand.ExecuteAsync(null);
        var workspace = window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!;
        var tree = workspace.FindControl<TreeDataGrid>("ProviderTreeGrid")!;
        var env = Assert.Single(owner.ProviderItems, item => item.Name == "Env");
        var envLabel = await GetLabelAsync(tree, env);
        Assert.True(envLabel.FindAncestorOfType<TreeDataGridRow>()!.TryGetCell(0)!.Focus(NavigationMethod.Tab));
        var originalSelection = owner.SelectedProvider;
        var originalChildren = env.LoadRequestVersion;
        var generation = owner.LatestExecutionRequestId;
        owner.CommandText = "# Preserve this command draft";

        Press(window, Key.F1, PhysicalKey.F1);
        await UiTestHost.WaitForAsync(() => owner.SelectedWorkspaceTab == RunspaceWorkspaceTab.Help &&
            owner.HelpContent is { Query: ProviderHelpTests.EnvironmentQuery, CommandType: "Provider" } && owner.HelpRequest is null);
        var article = Assert.IsType<HelpContent>(owner.HelpContent);
        Assert.Contains("Drives: Env:", article.ConceptSections[0].Blocks.Select(block => block.Text));
        if (article.IsPartialLocalHelp)
        {
            Assert.True(article.HasOnlineEnrichment);
            Assert.Contains(article.ConceptSections.SelectMany(section => section.Blocks), block => block.IsCode &&
                block.Text == "Get-Item -LiteralPath Env:HOME");
        }
        window.FindControl<MenuItem>("CenterMaximizeRunspaceMenuItem")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "provider-help-environment.png", shell.ContentRoot)));
        Assert.Same(originalSelection, owner.SelectedProvider);
        Assert.Equal(originalChildren, env.LoadRequestVersion);

        await vm.ToggleHelpTopicsCommand.ExecuteAsync(null);
        var filter = workspace.FindControl<TextBox>("HelpTopicsFilterBox")!;
        await UiTestHost.WaitForAsync(() => filter.IsEffectivelyVisible && !owner.HelpBrowser.IsLoading);
        Assert.True(filter.Focus());
        window.KeyTextInput("provider FileSystem");
        Assert.Equal("Provider", owner.HelpBrowser.SelectedTopic!.Kind);
        Assert.Equal("FileSystem", owner.HelpBrowser.SelectedTopic.Name);
        Press(window, Key.Enter, PhysicalKey.Enter);
        await UiTestHost.WaitForAsync(() => owner.HelpContent is { CommandName: "FileSystem", CommandType: "Provider" });
        vm.HelpBackCommand.Execute(null);
        Assert.Same(article, owner.HelpContent);
        Assert.Equal(generation, owner.LatestExecutionRequestId);
        Assert.Equal("# Preserve this command draft", owner.CommandText);
        Assert.DoesNotContain(owner.TranscriptBlocks, block => block.HasCommandText);

        await vm.NewRunspaceCommand.ExecuteAsync(null);
        var peer = vm.SelectedRunspace!;
        Assert.Null(peer.HelpContent);
        vm.SelectedRunspace = owner;
        Assert.Same(article, owner.HelpContent);
    }

    [AvaloniaFact]
    public async Task ProviderHelpMenuUsesThePointerRowRatherThanTheSelectedProvider()
    {
        var offline = new OnlineHelpEnrichmentService((_, _) => Task.FromResult(string.Empty));
        await using var shell = await UiTestHost.LaunchMainWindowAsync(configureServices: services =>
            services.AddSingleton<IOnlineHelpEnrichmentService>(offline));
        var (window, vm) = (shell.Window, shell.ViewModel);
        var owner = vm.SelectedRunspace!;
        owner.SelectedWorkspaceTab = RunspaceWorkspaceTab.ProviderExplorer;
        await vm.RefreshProvidersCommand.ExecuteAsync(null);
        var workspace = window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!;
        var tree = workspace.FindControl<TreeDataGrid>("ProviderTreeGrid")!;
        var env = Assert.Single(owner.ProviderItems, item => item.Name == "Env");
        var alias = Assert.Single(owner.ProviderItems, item => item.Name == "Alias");
        var envLabel = await GetLabelAsync(tree, env);
        Click(envLabel, MouseButton.Left);
        await UiTestHost.WaitForAsync(() => ReferenceEquals(env, owner.SelectedProvider));
        var aliasLabel = await GetLabelAsync(tree, alias);
        var row = aliasLabel.FindAncestorOfType<TreeDataGridRow>()!;
        var loads = alias.LoadRequestVersion;
        Click(aliasLabel, MouseButton.Right);
        await UiTestHost.WaitForAsync(() => row.ContextMenu?.IsOpen == true);
        var action = Assert.Single(row.ContextMenu!.Items.OfType<MenuItem>(), item => Equals(item.Header, "Provider Help"));
        await UiTestHost.WaitForAsync(() => action.Bounds.Width > 0);
        Click(action, MouseButton.Left);
        await UiTestHost.WaitForAsync(() => owner.HelpContent is { CommandName: "Alias", CommandType: "Provider" });
        Assert.Same(env, owner.SelectedProvider);
        Assert.Equal(loads, alias.LoadRequestVersion);
        Assert.False(alias.HasLoadedChildren);
        Assert.True(owner.HasHelpOnlineLink);
        Assert.Contains("Drives: Alias:", owner.HelpContent!.ConceptSections[0].Blocks.Select(block => block.Text));
    }

    private static async Task<TextBlock> GetLabelAsync(TreeDataGrid tree, ProviderItemViewModel item)
    {
        TextBlock? label = null;
        await UiTestHost.WaitForAsync(() => (label = tree.GetVisualDescendants().OfType<TextBlock>().FirstOrDefault(text =>
            text.IsEffectivelyVisible && text.Bounds.Width > 0 && text.Text == item.Name &&
            ReferenceEquals(text.FindAncestorOfType<TreeDataGridRow>()?.Model, item))) is not null);
        return label!;
    }

    private static void Click(Control item, MouseButton button)
    {
        var host = TopLevel.GetTopLevel(item)!;
        var point = item.TranslatePoint(new Point(item.Bounds.Width / 2, item.Bounds.Height / 2), host)!.Value;
        host.MouseMove(point);
        host.MouseDown(point, button);
        host.MouseUp(point, button);
    }

    private static void Press(TopLevel host, Key key, PhysicalKey physical)
    {
        host.KeyPress(key, RawInputModifiers.None, physical, null);
        host.KeyRelease(key, RawInputModifiers.None, physical, null);
    }
}
