using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.Tests;

public sealed partial class ResultsExplorerRowActionsUiTests
{
    [AvaloniaTheory]
    [InlineData(700)]
    [InlineData(1100)]
    public async Task HierarchyPathCopiesAndRevealsExactAncestorsWithoutChangingExpansion(int width)
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        window.Width = width;
        window.Height = width == 1100 ? 880 : 720;
        var vm = shell.ViewModel;
        var runspace = vm.SelectedRunspace!;
        var workspace = window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!;
        var grid = workspace.FindControl<TreeDataGrid>("HierarchicalResultsTreeGrid")!;
        var button = workspace.FindControl<Button>("ResultHierarchyPathButton")!;
        var pathText = workspace.FindControl<TextBlock>("ResultHierarchyPathText")!;
        runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.ResultsExplorer;
        runspace.CommandText = """
            $route = [pscustomobject]@{
                Status = 'Ready'
                Stations = [ordered]@{
                    Harbor = @([ordered]@{ Relay = [ordered]@{ State = 'Online'; LatencyMs = 12 } })
                    Hilltop = @('Standby')
                }
            }
            $route
            $route
            """;
        await vm.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.ResultRows.Count == 2);
        runspace.IsHierarchicalResultsMode = true;
        var source = runspace.HierarchicalResultsTreeSource!;
        var selection = source.RowSelection!;
        var root = new IndexPath(1);
        var stations = await ExpandToAsync(root, "Stations");
        var harbor = await ExpandToAsync(stations, "Harbor");
        var first = await ExpandToAsync(harbor, "0");
        var relay = await ExpandToAsync(first, "Relay");
        var state = await ExpandToAsync(relay, "State");
        selection.SelectedIndex = state;
        await UiTestHost.WaitForAsync(() => button.IsEffectivelyVisible);
        await RealizeHierarchyPathRowAsync(grid, state);
        Assert.Equal("Output [1] \u203a \u2026 \u203a Relay \u203a State", pathText.Text);
        var fullPath = "Output [1] \u203a Stations \u203a Harbor \u203a [0] \u203a Relay \u203a State";
        Assert.Equal(fullPath, ToolTip.GetTip(button));

        if (width == 1100)
        {
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "results-hierarchy-path.png", shell.ContentRoot)));
        }
        await OpenMenuAsync();
        if (width == 1100)
        {
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(TopLevel.GetTopLevel(button.ContextMenu!)!,
                "results-hierarchy-path-menu.png", shell.ContentRoot)));
        }
        await PickAsync(item => Equals(item.Header, "Copy Result Path"));
        Assert.Equal(fullPath, await window.Clipboard!.TryGetTextAsync());
        Assert.Equal(state, selection.SelectedIndex);

        Assert.True((await RealizeHierarchyPathRowAsync(grid, state)).TryGetCell(0)!.Focus());
        Press(window, Key.Up, PhysicalKey.ArrowUp, RawInputModifiers.Alt);
        var relayRow = await FindRowAsync(grid, model => model is HierarchicalResultNodeViewModel { Name: "Relay" });
        await UiTestHost.WaitForAsync(() => selection.SelectedIndex == relay && relayRow.IsKeyboardFocusWithin);
        Assert.Same(relayRow.Model, selection.SelectedItem);

        await OpenMenuAsync();
        await PickAsync(item => AutomationProperties.GetName(item) == "Go to Output [1]");
        var rootRow = await FindRowAsync(grid, model => ReferenceEquals(model, source.Items.ElementAt(1)));
        await UiTestHost.WaitForAsync(() => selection.SelectedIndex == root && rootRow.IsKeyboardFocusWithin);
        Assert.Equal("Output [1]", pathText.Text);
        Assert.True(source.Rows.ModelIndexToRowIndex(state) >= 0);
        Assert.True(source.Rows.ModelIndexToRowIndex(new IndexPath(0).Append(0)) < 0);
        Assert.True(runspace.IsHierarchicalResultsMode);

        async Task<IndexPath> ExpandToAsync(IndexPath parentPath, string name)
        {
            Assert.True(source.TryGetModelAt(parentPath, out var parent));
            source.Expand(parentPath);
            await UiTestHost.WaitForAsync(() => parent!.Children.Any(node => node.Name == name && !node.IsPlaceholder));
            return parentPath.Append(parent!.Children.IndexOf(Assert.Single(parent.Children, node => node.Name == name)));
        }

        async Task OpenMenuAsync()
        {
            Click(window, button);
            await UiTestHost.WaitForAsync(() => button.ContextMenu?.IsOpen == true);
        }

        async Task PickAsync(Func<MenuItem, bool> match)
        {
            var menu = button.ContextMenu!;
            var item = Assert.Single(menu.Items.OfType<MenuItem>().Where(match));
            await UiTestHost.WaitForAsync(() => item.IsEffectivelyVisible && item.Bounds.Height > 0);
            Click(Assert.IsAssignableFrom<TopLevel>(TopLevel.GetTopLevel(item)), item);
            await UiTestHost.WaitForAsync(() => !menu.IsOpen);
        }
    }

    [AvaloniaFact]
    public async Task HierarchyPathHonorsSelectionVetoAndRetiresActionsAcrossRunspaces()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        var vm = shell.ViewModel;
        var runspace = vm.SelectedRunspace!;
        var workspace = window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!;
        var grid = workspace.FindControl<TreeDataGrid>("HierarchicalResultsTreeGrid")!;
        var button = workspace.FindControl<Button>("ResultHierarchyPathButton")!;
        runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.ResultsExplorer;
        runspace.CommandText = "[pscustomobject]@{ State = 'Ready' }";
        await vm.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.HierarchicalResultRoots.Count == 1);
        runspace.IsHierarchicalResultsMode = true;
        var source = runspace.HierarchicalResultsTreeSource!;
        var path = new IndexPath(0, 0);
        source.Expand(new IndexPath(0));
        var child = await RealizeHierarchyPathRowAsync(grid, path);
        Click(window, child.TryGetCell(0)!);
        Assert.Equal(path, source.RowSelection!.SelectedIndex);

        var vetoed = false;
        System.ComponentModel.CancelEventHandler veto = (_, args) => { vetoed = true; args.Cancel = true; };
        grid.SelectionChanging += veto;
        Press(window, Key.Up, PhysicalKey.ArrowUp, RawInputModifiers.Alt);
        grid.SelectionChanging -= veto;
        Assert.True(vetoed);
        Assert.Equal(path, source.RowSelection.SelectedIndex);

        Click(window, button);
        await UiTestHost.WaitForAsync(() => button.ContextMenu?.IsOpen == true);
        var retired = Assert.Single(button.ContextMenu!.Items.OfType<MenuItem>(),
            item => AutomationProperties.GetName(item) == "Go to Output [0]");
        await vm.NewRunspaceCommand.ExecuteAsync(null);
        Assert.False(button.IsVisible);
        retired.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Assert.Equal(path, source.RowSelection.SelectedIndex);
        Assert.NotSame(runspace, vm.SelectedRunspace);
        vm.SelectedRunspace = runspace;
        await UiTestHost.WaitForAsync(() => button.IsEffectivelyVisible);
        Assert.Equal(path, source.RowSelection.SelectedIndex);
    }

    private static async Task<TreeDataGridRow> RealizeHierarchyPathRowAsync(TreeDataGrid grid, IndexPath path)
    {
        await UiTestHost.WaitForAsync(() => grid.IsEffectivelyVisible && grid.RowsPresenter is not null &&
            grid.Rows?.ModelIndexToRowIndex(path) >= 0);
        var row = Assert.IsType<TreeDataGridRow>(grid.RowsPresenter!.BringIntoView(grid.Rows!.ModelIndexToRowIndex(path)));
        await UiTestHost.WaitForAsync(() => row.TryGetCell(0) is { Bounds.Width: > 0 });
        return row;
    }
}
