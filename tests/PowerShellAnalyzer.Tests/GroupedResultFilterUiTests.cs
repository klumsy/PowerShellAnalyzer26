using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.Tests;

public sealed class GroupedResultFilterUiTests
{
    [AvaloniaFact]
    public async Task FilterMatchesHiddenCellsWithoutLosingSelectionDisclosureOrUnderlyingCapture()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        window.Width = window.MinWidth;
        window.Height = 680;
        var vm = shell.ViewModel;
        var runspace = Assert.Single(vm.Runspaces);
        var workspace = window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!;
        var (button, flyout, input, apply, clear) = Controls(workspace);
        await PopulateAsync(shell, runspace);
        runspace.SelectedResultGrouping = "Station";
        vm.SetGroupedResultColumnVisible(runspace, "Status", false);
        var original = runspace.GroupedResultsTreeSource!;
        original.Expand(new IndexPath(0));
        original.Expand(new IndexPath(1));
        var north = original.Items.Single(node => node.GroupKey == "North");
        var south = original.Items.Single(node => node.GroupKey == "South");
        Assert.True(north.IsGroupExpanded && south.IsGroupExpanded);
        var leaf = north.Children.Single(node => node.Row?.OutputIndex == 0).Row!;
        var northIndex = Array.IndexOf(original.Items.ToArray(), north);
        original.RowSelection!.SelectedIndex = new IndexPath(northIndex,
            north.Children.IndexOf(north.Children.Single(node => ReferenceEquals(node.Row, leaf))));
        await UiTestHost.WaitForAsync(() => ReferenceEquals(leaf.Source, runspace.CurrentInspectorRawValue));
        var inspected = runspace.SelectedInspectorTarget;
        var capturedHierarchy = runspace.HierarchicalResultRoots.ToArray();
        var grid = workspace.FindControl<TreeDataGrid>("ResultsTreeGrid")!;
        var gridHeight = grid.Bounds.Height;

        await OpenFilterAsync(button, flyout, input);
        var panel = workspace.FindControl<StackPanel>("ResultFilterContent")!;
        var origin = workspace.PointToClient(panel.PointToScreen(default));
        Assert.True(origin.X >= 0 && origin.X + panel.Bounds.Width <= workspace.Bounds.Width,
            $"Filter body used x={origin.X}, width={panel.Bounds.Width} in a {workspace.Bounds.Width}-DIP workspace.");
        input.Text = "north warning";
        Assert.Same(original, grid.Source);
        Assert.Equal(3, runspace.VisibleResultRows.Count);
        await UiTestHost.WaitForAsync(() => apply.IsEffectivelyEnabled);
        Assert.Equal(gridHeight, grid.Bounds.Height, precision: 1);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "results-filter-staged-700.png", shell.ContentRoot)));
        TopLevel.GetTopLevel(input)!.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        await UiTestHost.WaitForAsync(() => runspace.HasGroupedResultFilter && !flyout.IsOpen &&
            runspace.VisibleResultRows.Count == 1 && !ReferenceEquals(grid.Source, original));
        Assert.True(grid.Bounds.Height >= gridHeight);
        Assert.Same(leaf, Assert.Single(runspace.VisibleResultRows));
        Assert.Same(leaf, runspace.SelectedResultRow);
        Assert.Same(inspected, runspace.SelectedInspectorTarget);
        Assert.Equal("1 of 3 rows visible. Filtered.", runspace.ResultSummaryText);
        Assert.DoesNotContain("Status", runspace.GetDisplayedGroupedResultColumns());
        Assert.Equal(capturedHierarchy, runspace.HierarchicalResultRoots);
        Assert.DoesNotContain(runspace.GroupedResultsTreeSource!.Items, node => node.GroupKey == "South");
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "results-filter-applied-700.png", shell.ContentRoot)));

        runspace.IsHierarchicalResultsMode = true;
        Assert.False(button.IsEffectivelyVisible);
        Assert.Equal(capturedHierarchy, runspace.HierarchicalResultRoots);
        runspace.IsHierarchicalResultsMode = false;
        Assert.True(button.IsEffectivelyVisible);
        await OpenFilterAsync(button, flyout, input);
        Assert.Equal("north warning", input.Text);
        Click(clear);
        await UiTestHost.WaitForAsync(() => !flyout.IsOpen && !runspace.HasGroupedResultFilter &&
            runspace.VisibleResultRows.Count == 3 && ReferenceEquals(grid.Source, runspace.GroupedResultsTreeSource));
        Assert.Same(leaf, runspace.SelectedResultRow);
        Assert.Same(inspected, runspace.SelectedInspectorTarget);
        Assert.All(runspace.GroupedResultsTreeSource!.Items, node => Assert.True(node.IsGroupExpanded));
    }

    [AvaloniaFact]
    public async Task AnEmptyFilterCanBeClearedAndAnOldDraftCannotFilterTheNextExecution()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        var workspace = shell.Window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!;
        var (button, flyout, input, apply, clear) = Controls(workspace);
        await PopulateAsync(shell, runspace);
        var target = runspace.SelectedInspectorTarget;
        await OpenFilterAsync(button, flyout, input);
        input.Text = "missing";
        Click(apply);
        await UiTestHost.WaitForAsync(() => runspace.HasGroupedResultFilter && !flyout.IsOpen);
        Assert.Empty(runspace.VisibleResultRows);
        Assert.Same(target, runspace.SelectedInspectorTarget);
        Assert.Equal(3, runspace.ResultRows.Count);

        await OpenFilterAsync(button, flyout, input);
        Click(clear);
        await UiTestHost.WaitForAsync(() => !runspace.HasGroupedResultFilter && !flyout.IsOpen);
        Assert.Equal(3, runspace.VisibleResultRows.Count);

        await OpenFilterAsync(button, flyout, input);
        input.Text = "north";
        await PopulateAsync(shell, runspace);
        Assert.False(flyout.IsOpen);
        apply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.False(runspace.HasGroupedResultFilter);
        Assert.Equal(3, runspace.VisibleResultRows.Count);
    }

    [AvaloniaFact]
    public async Task SwitchKeepsEachAppliedFilterWithoutCarryingAnOpenDraftToTheOtherRunspace()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var vm = shell.ViewModel;
        var first = Assert.Single(vm.Runspaces);
        var workspace = shell.Window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!;
        var (button, flyout, input, apply, _) = Controls(workspace);
        await PopulateAsync(shell, first);
        await FilterAsync(first, "Harbor");
        await OpenFilterAsync(button, flyout, input);
        input.Text = "Cliff";

        await vm.NewRunspaceCommand.ExecuteAsync(null);
        var second = Assert.IsType<RunspaceTabViewModel>(vm.SelectedRunspace);
        Assert.NotSame(first, second);
        Assert.False(flyout.IsOpen);
        await PopulateAsync(shell, second);
        apply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.False(second.HasGroupedResultFilter);
        Assert.Equal("Harbor", Assert.Single(first.VisibleResultRows)["Name"]);
        await FilterAsync(second, "Beach");

        vm.SelectedRunspace = first;
        await OpenFilterAsync(button, flyout, input);
        Assert.Equal("Harbor", input.Text);
        await PopulateAsync(shell, first);
        Assert.False(flyout.IsOpen);
        Assert.False(first.HasGroupedResultFilter);
        Assert.True(second.HasGroupedResultFilter);
        Assert.Equal("Beach", Assert.Single(second.VisibleResultRows)["Name"]);

        async Task FilterAsync(RunspaceTabViewModel runspace, string query)
        {
            await OpenFilterAsync(button, flyout, input);
            input.Text = query;
            Click(apply);
            await UiTestHost.WaitForAsync(() => runspace.HasGroupedResultFilter && !flyout.IsOpen);
            Assert.Equal(query, Assert.Single(runspace.VisibleResultRows)["Name"]);
        }
    }

    private static (Button Opener, Flyout Flyout, TextBox Input, Button Apply, Button Clear) Controls(RunspaceWorkspaceView workspace)
    {
        var button = workspace.FindControl<Button>("ResultFilterButton")!;
        return (button, Assert.IsType<Flyout>(button.Flyout), workspace.FindControl<TextBox>("ResultFilterInput")!,
            workspace.FindControl<Button>("ResultFilterApply")!, workspace.FindControl<Button>("ResultFilterClear")!);
    }

    private static async Task PopulateAsync(UiShellHandle shell, RunspaceTabViewModel runspace)
    {
        runspace.CommandText = """
            [pscustomobject]@{ Name='Harbor'; Station='North'; Status='Warning'; Reading=42 }
            [pscustomobject]@{ Name='Cliff'; Station='North'; Status='Ready'; Reading=13 }
            [pscustomobject]@{ Name='Beach'; Station='South'; Status='Warning'; Reading=27 }
            """;
        await shell.ViewModel.RunCommandCommand.ExecuteAsync(null);
        runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.ResultsExplorer;
        await UiTestHost.WaitForAsync(() => shell.ViewModel.CanFilterGroupedResults(runspace) &&
            runspace.VisibleResultRows.Count == 3);
    }

    private static async Task OpenFilterAsync(Button button, Flyout flyout, TextBox input)
    {
        Click(button);
        await UiTestHost.WaitForAsync(() => flyout.IsOpen && input.IsFocused && input.Bounds.Width > 0);
    }

    private static void Click(Control control)
    {
        var top = TopLevel.GetTopLevel(control)!;
        var point = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), top)!.Value;
        top.MouseDown(point, MouseButton.Left);
        top.MouseUp(point, MouseButton.Left);
    }
}
