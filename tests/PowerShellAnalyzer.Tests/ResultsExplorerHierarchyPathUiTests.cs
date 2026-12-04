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
    public async Task HierarchyOverviewFoldsOnlyRootsAndRestoresExactLoadedRowsWithRealInput()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        window.Width = 920;
        var vm = shell.ViewModel;
        var runspace = vm.SelectedRunspace!;
        var workspace = window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!;
        var grid = workspace.FindControl<TreeDataGrid>("HierarchicalResultsTreeGrid")!;
        var pathButton = workspace.FindControl<Button>("ResultHierarchyPathButton")!;
        runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.ResultsExplorer;
        runspace.CommandText = """
            'Harbor', 'Ridge', 'Valley' | ForEach-Object {
                [pscustomobject]@{
                    Station = $_
                    Relay = [ordered]@{ State = 'Online'; Samples = @(12, 15, 17) }
                    Notes = [ordered]@{ Owner = 'Operations'; Next = 'Review' }
                }
            }
            """;
        await vm.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.HierarchicalResultRoots.Count == 3);
        var history = runspace.ResultHistory;
        runspace.IsHierarchicalResultsMode = true;
        var source = runspace.HierarchicalResultsTreeSource!;
        var selection = source.RowSelection!;
        var root0 = new IndexPath(0);
        var root1 = new IndexPath(1);
        var root2 = new IndexPath(2);
        var first = await OpenChildAsync(root0, "Station");
        var relay = await OpenChildAsync(root1, "Relay");
        var state = await OpenChildAsync(relay, "State");
        var notes = await OpenChildAsync(root1, "Notes");
        var untouched = runspace.HierarchicalResultRoots[2];
        Assert.True(Assert.Single(untouched.Children).IsPlaceholder);
        Assert.True(source.TryGetModelAt(state, out var original));

        var selected = await RealizeHierarchyPathRowAsync(grid, state);
        Click(window, selected.TryGetCell(0)!);
        Assert.Equal(state, selection.SelectedIndex);

        var vetoed = false;
        System.ComponentModel.CancelEventHandler veto = (_, args) => { vetoed = true; args.Cancel = true; };
        grid.SelectionChanging += veto;
        ToggleShortcut();
        grid.SelectionChanging -= veto;
        Assert.True(vetoed);
        Assert.Equal(state, selection.SelectedIndex);
        Assert.True(source.Rows.Count > 3);

        await PickPathActionAsync("Show Only Output Rows");
        await UiTestHost.WaitForAsync(() => source.Rows.Count == 3 && selection.SelectedIndex == root1);
        Assert.True(Assert.Single(untouched.Children).IsPlaceholder);
        Assert.True(source.TryGetModelAt(state, out var hidden));
        Assert.Same(original, hidden);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "results-hierarchy-output-overview.png", shell.ContentRoot)));

        var output = await RealizeHierarchyPathRowAsync(grid, root1);
        Assert.True(output.TryGetCell(0)!.Focus());
        ToggleShortcut();
        await UiTestHost.WaitForAsync(() => selection.SelectedIndex == state && ReferenceEquals(selection.SelectedItem, original));
        var restored = await RealizeHierarchyPathRowAsync(grid, state);
        await UiTestHost.WaitForAsync(() => restored.IsKeyboardFocusWithin);
        Assert.True(source.Rows.ModelIndexToRowIndex(first) >= 0);
        Assert.True(source.Rows.ModelIndexToRowIndex(notes) >= 0);
        Assert.True(source.Rows.ModelIndexToRowIndex(notes.Append(0)) < 0);
        Assert.True(Assert.Single(untouched.Children).IsPlaceholder);
        Assert.Same(history, runspace.ResultHistory);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "results-hierarchy-overview-restored.png", shell.ContentRoot)));

        ToggleShortcut();
        await UiTestHost.WaitForAsync(() => source.Rows.Count == 3);
        await vm.NewRunspaceCommand.ExecuteAsync(null);
        Assert.NotSame(runspace, vm.SelectedRunspace);
        Assert.Equal(3, source.Rows.Count);
        vm.SelectedRunspace = runspace;
        await UiTestHost.WaitForAsync(() => grid.IsEffectivelyVisible && ReferenceEquals(grid.Source, source));
        var other = await RealizeHierarchyPathRowAsync(grid, root2);
        Click(window, other.TryGetCell(0)!);
        ToggleShortcut();
        await UiTestHost.WaitForAsync(() => source.Rows.ModelIndexToRowIndex(state) >= 0);
        Assert.Equal(root2, selection.SelectedIndex);
        Assert.True(Assert.Single(untouched.Children).IsPlaceholder);

        // A different capture can reuse the same ordinal, but must not inherit old branches.
        other = await RealizeHierarchyPathRowAsync(grid, root2);
        Assert.True(other.TryGetCell(0)!.Focus());
        ToggleShortcut();
        await UiTestHost.WaitForAsync(() => source.Rows.Count == 3);
        runspace.CommandText = "[pscustomobject]@{ State = 'New capture' }";
        await vm.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.HierarchicalResultRoots.Count == 1 &&
            !ReferenceEquals(history, runspace.ResultHistory));
        var replacement = runspace.HierarchicalResultRoots[0];
        var replacementRow = await RealizeHierarchyPathRowAsync(grid, root0);
        Click(window, replacementRow.TryGetCell(0)!);
        ToggleShortcut();
        Assert.True(Assert.Single(replacement.Children).IsPlaceholder);
        Assert.Equal(1, source.Rows.Count);
        Assert.Same(replacement, selection.SelectedItem);

        void ToggleShortcut() => Press(window, Key.G, PhysicalKey.G, RawInputModifiers.Control | RawInputModifiers.Shift);

        async Task<IndexPath> OpenChildAsync(IndexPath path, string name)
        {
            Assert.True(source.TryGetModelAt(path, out var node));
            source.Expand(path);
            await UiTestHost.WaitForAsync(() => node!.Children.Any(item => item.Name == name && !item.IsPlaceholder));
            return path.Append(node!.Children.IndexOf(Assert.Single(node.Children, item => item.Name == name)));
        }

        async Task PickPathActionAsync(string label)
        {
            await UiTestHost.WaitForAsync(() => pathButton.IsEffectivelyVisible);
            Click(window, pathButton);
            await UiTestHost.WaitForAsync(() => pathButton.ContextMenu?.IsOpen == true);
            var menu = pathButton.ContextMenu!;
            var item = Assert.Single(menu.Items.OfType<MenuItem>(), option => Equals(option.Header, label));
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
