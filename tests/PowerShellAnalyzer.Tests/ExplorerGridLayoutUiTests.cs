using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.Tests;

public sealed class ExplorerGridLayoutUiTests
{
    [AvaloniaTheory]
    [InlineData(350)]
    [InlineData(760)]
    public async Task ExplorerGridsKeepControlsAndColumnsUsableAtPaneWidth(int width)
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        var workspace = shell.Window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!;
        var tabs = workspace.FindControl<TabControl>("ResultTabControl")!;
        var toolbar = workspace.FindControl<WrapPanel>("ResultsExplorerToolbar")!;
        var grouped = workspace.FindControl<TreeDataGrid>("ResultsTreeGrid")!;
        var hierarchical = workspace.FindControl<TreeDataGrid>("HierarchicalResultsTreeGrid")!;
        var mode = workspace.FindControl<ToggleSwitch>("ResultHierarchicalToggle")!;
        var summary = workspace.FindControl<TextBlock>("ResultsExplorerSummary")!;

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
        Assert.True(toolbar.Children[^1].Bounds.Top < toolbar.Children[0].Bounds.Bottom,
            $"Toolbar {toolbar.Bounds}, controls: {string.Join("; ", toolbar.Children.Select(control => control.Bounds))}");
        Assert.InRange(summary.Bounds.Height, 1, 18);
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
        var providerLabels = new[] { "Name", "Value", "FileSystem" };
        Assert.All(providerLabels, text =>
        {
            var labels = detailsGrid.GetVisualDescendants().OfType<TextBlock>()
                .Where(label => label.IsEffectivelyVisible && label.Text == text && label.Bounds.Width > 0).ToArray();
            Assert.NotEmpty(labels);
            Assert.All(labels, label =>
            {
                var line = Assert.Single(label.TextLayout.TextLines);
                Assert.False(line.HasCollapsed, $"{text} was truncated in a {width} DIP provider pane.");
                Assert.InRange(line.Width, 0, label.Bounds.Width + 1);
            });
        });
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
    public async Task ResultsExplorerKeepsTheHierarchyUsableAtTheWorkbenchCenterMinimum()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var runspace = shell.ViewModel.SelectedRunspace!;
        var workspace = shell.Window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!;
        var toolbar = workspace.FindControl<WrapPanel>("ResultsExplorerToolbar")!;
        var hierarchy = workspace.FindControl<TreeDataGrid>("HierarchicalResultsTreeGrid")!;
        var summary = workspace.FindControl<TextBlock>("ResultsExplorerSummary")!;
        var mode = workspace.FindControl<ToggleSwitch>("ResultHierarchicalToggle")!;

        shell.ViewModel.IsFileExplorerVisible = true;
        shell.Window.Width = 800;
        shell.Window.SetSidebarPaneWidth(640);
        shell.Window.SetInspectorPaneWidth(640);
        runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.ResultsExplorer;
        runspace.CommandText = "[pscustomobject]@{ Name = 'alpha'; Meta = @{ Members = @('db', 'api') } }";
        await shell.ViewModel.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => Math.Abs(workspace.Bounds.Width - 280) < 0.5 &&
            mode.IsEffectivelyVisible && !runspace.IsBusy && runspace.VisibleResultRows.Count == 1);

        AssertWrapPanelFits(toolbar, 4);
        Assert.InRange(toolbar.Bounds.Height, 1, 62);
        Assert.InRange(summary.Bounds.Height, 1, 18);
        Assert.True(mode.Focus());
        shell.Window.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
        shell.Window.KeyRelease(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
        await UiTestHost.WaitForAsync(() => HasTreeHeader(hierarchy));
        Assert.All(hierarchy.Columns!, column => Assert.True(column.ActualWidth > 0));
        Assert.InRange(hierarchy.Columns!.Sum(column => column.ActualWidth), 240, hierarchy.Bounds.Width);
        var root = UiTestHost.FindRequiredDescendant<TreeDataGridRow>(hierarchy);
        var rowPoint = root.TranslatePoint(new Point(60, root.Bounds.Height / 2), shell.Window)!.Value;
        shell.Window.MouseDown(rowPoint, MouseButton.Left);
        shell.Window.MouseUp(rowPoint, MouseButton.Left);
        shell.Window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        shell.Window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        await UiTestHost.WaitForAsync(() => hierarchy.GetVisualDescendants().OfType<TreeDataGridRow>()
            .Any(row => row is { IsEffectivelyVisible: true, Model: HierarchicalResultNodeViewModel { Name: "Meta" } }));
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(shell.Window, "results-hierarchy-280.png", shell.ContentRoot)));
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
