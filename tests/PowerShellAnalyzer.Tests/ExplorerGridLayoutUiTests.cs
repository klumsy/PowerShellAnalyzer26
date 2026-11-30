using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.Tests;

public sealed class ExplorerGridLayoutUiTests
{
    [AvaloniaTheory]
    [InlineData(350, true)]
    [InlineData(760, false)]
    public async Task ExplorerGridsKeepControlsAndColumnsUsableAtPaneWidth(int width, bool toolbarWraps)
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        var workspace = shell.Window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!;
        var tabs = workspace.FindControl<TabControl>("ResultTabControl")!;
        var toolbar = workspace.FindControl<WrapPanel>("ResultsExplorerToolbar")!;
        var grouped = workspace.FindControl<TreeDataGrid>("ResultsTreeGrid")!;
        var hierarchical = workspace.FindControl<TreeDataGrid>("HierarchicalResultsTreeGrid")!;
        var mode = workspace.FindControl<ToggleSwitch>("ResultHierarchicalToggle")!;

        runspace.CommandText = """
            [pscustomobject]@{ Name = 'alpha'; Status = 'Ready'; Count = 2 }
            [pscustomobject]@{ Name = 'beta'; Status = 'Blocked'; Count = 4 }
            """;
        await shell.ViewModel.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.VisibleResultRows.Count == 2);

        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            workspace.Width = width;
            tabs.SelectedIndex = (int)RunspaceWorkspaceTab.ResultsExplorer;
        });
        await UiTestHost.WaitForAsync(() => Math.Abs(workspace.Bounds.Width - width) < 0.5 &&
            toolbar.IsEffectivelyVisible && toolbar.Bounds.Height > 0 && HasTreeHeader(grouped));

        AssertWrapPanelFits(toolbar, 4);
        Assert.Equal(toolbarWraps, toolbar.Children[^1].Bounds.Top >= toolbar.Children[0].Bounds.Bottom);
        AssertGridHeader(grouped);
        await CaptureAsync($"explorer-grid-results-{width}.png");

        await Dispatcher.UIThread.InvokeAsync(() => mode.IsChecked = true);
        await UiTestHost.WaitForAsync(() => !grouped.IsEffectivelyVisible && HasTreeHeader(hierarchical));
        AssertGridHeader(hierarchical);

        var providerPane = workspace.FindControl<Grid>("ProviderExplorerPane")!;
        var providerTree = workspace.FindControl<TreeDataGrid>("ProviderTreeGrid")!;
        var providerSplitter = workspace.FindControl<GridSplitter>("ProviderExplorerSplitter")!;
        var detailsPane = workspace.FindControl<Grid>("ProviderDetailsPane")!;
        var detailsActions = workspace.FindControl<WrapPanel>("ProviderDetailsActions")!;
        var detailsGrid = workspace.FindControl<DataGrid>("ProviderDetailsGrid")!;

        await UiTestHost.WaitForAsync(() => runspace.ProviderItems.Count > 0);
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            tabs.SelectedIndex = (int)RunspaceWorkspaceTab.ProviderExplorer;
            runspace.ProviderTreeSource!.RowSelection!.Select(0);
        });
        await UiTestHost.WaitForAsync(() => HasTreeHeader(providerTree) && runspace.InspectorEntries.Count > 0 &&
            providerSplitter.Bounds.Width > 0 && detailsPane.Bounds.Width > 0 &&
            detailsGrid.GetVisualDescendants().OfType<DataGridColumnHeader>()
                .Any(header => header.IsEffectivelyVisible && header.Bounds.Height > 0 && Equals(header.Content, "Value")));

        AssertGridHeader(providerTree);
        AssertWrapPanelFits(detailsActions, 2);
        await CaptureAsync($"explorer-grid-provider-{width}.png");
        Assert.True(providerTree.Bounds.Right <= providerSplitter.Bounds.Left + 0.5,
            $"Tree {providerTree.Bounds}, splitter {providerSplitter.Bounds}, provider pane {providerPane.Bounds}.");
        Assert.True(providerSplitter.Bounds.Right <= detailsPane.Bounds.Left + 0.5);
        Assert.True(detailsPane.Bounds.Right <= providerPane.Bounds.Width + 0.5);
        Assert.All(detailsGrid.Columns, column => Assert.True(column.ActualWidth >= column.MinWidth - 0.5));
        Assert.True(detailsGrid.Columns.Sum(column => column.ActualWidth) <= detailsGrid.Bounds.Width + 0.5);

        async Task CaptureAsync(string fileName)
        {
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(shell.Window, fileName, shell.ContentRoot)));
        }
    }

    [AvaloniaFact]
    public async Task CommandInputKeepsUsableWidthInCompactWorkbench()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var workspace = shell.Window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!;
        var commandInput = workspace.FindControl<TextBox>("CommandBox")!;

        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            shell.Window.Width = 800;
            shell.Window.Height = 700;
        });
        await UiTestHost.WaitForAsync(() => Math.Abs(shell.Window.Bounds.Width - 800) < 0.5 && commandInput.Bounds.Width > 0);

        Assert.True(commandInput.Bounds.Width >= 110, $"Command input is only {commandInput.Bounds.Width}px wide.");
        Assert.Equal("Command", commandInput.PlaceholderText);
        Assert.Equal("Command", AutomationProperties.GetName(commandInput));

        await Dispatcher.UIThread.InvokeAsync(() => shell.ViewModel.SelectedRunspace!.IsDebuggerStopped = true);
        await UiTestHost.WaitForAsync(() => commandInput.PlaceholderText == "Debug Console");
        Assert.Equal("Debug Console", AutomationProperties.GetName(commandInput));
    }

    private static bool HasTreeHeader(TreeDataGrid grid) => grid.IsEffectivelyVisible &&
        grid.GetVisualDescendants().OfType<TreeDataGridColumnHeader>().Any(header => header.Bounds.Height > 0);

    private static void AssertGridHeader(TreeDataGrid grid)
    {
        var header = UiTestHost.FindRequiredDescendant<TreeDataGridColumnHeader>(grid);
        Assert.Equal(FontWeight.SemiBold, header.FontWeight);
        Assert.True(header.Bounds.Height >= 24);
    }

    private static void AssertWrapPanelFits(WrapPanel panel, int expectedChildren)
    {
        var controls = panel.Children.ToArray();
        Assert.Equal(expectedChildren, controls.Length);
        for (var i = 0; i < controls.Length; ++i)
        {
            var bounds = controls[i].Bounds;
            Assert.InRange(bounds.Left, -0.5, panel.Bounds.Width);
            Assert.InRange(bounds.Top, -0.5, panel.Bounds.Height);
            Assert.InRange(bounds.Right, 1, panel.Bounds.Width + 0.5);
            Assert.InRange(bounds.Bottom, 1, panel.Bounds.Height + 0.5);
            foreach (var previous in controls.Take(i))
            {
                Assert.False(bounds.Intersects(previous.Bounds), $"{bounds} overlaps {previous.Bounds}.");
            }
        }
    }
}
