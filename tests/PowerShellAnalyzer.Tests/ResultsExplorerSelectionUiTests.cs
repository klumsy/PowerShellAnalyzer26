using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.Tests;

public sealed class ResultsExplorerSelectionUiTests
{
    [AvaloniaFact]
    public async Task FirstResultCanBeSelectedAndInspectedWhilePipelineWaitsAtBarrier()
    {
        using var barrier = new PipelineTestBarrier();
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        var workspace = UiTestHost.FindRequiredDescendant<RunspaceWorkspaceView>(shell.Window);
        var tabs = workspace.FindControl<TabControl>("ResultTabControl")!;
        var grid = workspace.FindControl<TreeDataGrid>("ResultsTreeGrid")!;
        var picker = UiTestHost.FindRequiredDescendant<ComboBox>(shell.Window, "InspectorTargetPicker");
        tabs.SelectedIndex = (int)RunspaceWorkspaceTab.ResultsExplorer;

        runspace.CommandText = $$"""
            [pscustomobject]@{ Name = 'early'; Count = 7 }
            {{barrier.WaitScript}}
            [pscustomobject]@{ Name = 'late'; Count = 8 }
            """;
        try
        {
            await shell.ViewModel.RunCommandCommand.ExecuteAsync(null);
            await UiTestHost.WaitForAsync(() => barrier.IsReached && runspace.IsBusy && runspace.VisibleResultRows.Count == 1);
            runspace.SelectedResultGrouping = RunspaceTabViewModel.NoResultGrouping;

            TreeDataGridRow? firstRow = null;
            await UiTestHost.WaitForAsync(() =>
                (firstRow = FindRow(grid, model => model is ResultTreeNodeViewModel { Row.OutputIndex: 0 })) is not null);
            await ClickAsync(shell.Window, firstRow!);
            await UiTestHost.WaitForAsync(() => firstRow!.IsSelected && runspace.SelectedResultRow?.OutputIndex == 0 &&
                picker.SelectedItem is InspectorTargetViewModel target && ReferenceEquals(runspace.ResultRows[0], target.RawValue) &&
                runspace.InspectorEntries.Any(property => property.Name == "Name" && property.DisplayValue == "early"));
            Assert.True(runspace.IsBusy);
            Assert.False(barrier.IsReleased);
            Assert.Single(runspace.ResultRows);
        }
        finally
        {
            barrier.Release();
        }

        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.VisibleResultRows.Count == 2 &&
            runspace.CurrentInspectorSnapshot is { IsPreview: false });
        Assert.Equal(0, runspace.SelectedResultRow?.OutputIndex);
        Assert.Same(runspace.ResultRows[0], runspace.CurrentInspectorRawValue);
    }

    [AvaloniaFact]
    public async Task ResultsExplorerKeepsTheSelectedOccurrenceAndInspectorAlignedAcrossSortAndModes()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        var workspace = UiTestHost.FindRequiredDescendant<RunspaceWorkspaceView>(shell.Window);
        var tabs = workspace.FindControl<TabControl>("ResultTabControl")!;
        var grouped = workspace.FindControl<TreeDataGrid>("ResultsTreeGrid")!;
        var hierarchy = workspace.FindControl<TreeDataGrid>("HierarchicalResultsTreeGrid")!;
        var mode = workspace.FindControl<ToggleButton>("ResultHierarchicalToggle")!;
        var direction = workspace.FindControl<ToggleButton>("ResultSortDirectionToggle")!;
        var picker = UiTestHost.FindRequiredDescendant<ComboBox>(shell.Window, "InspectorTargetPicker");

        runspace.CommandText = """
            $same = [pscustomobject]@{ Name = 'dup'; Count = 9; Details = [pscustomobject]@{ Owner = 'delta' } }
            [pscustomobject]@{ Name = 'alpha'; Count = 1; Details = [pscustomobject]@{ Owner = 'alfa' } }
            [pscustomobject]@{ Name = 'beta'; Count = 2; Details = [pscustomobject]@{ Owner = 'bravo' } }
            $same
            $same
            """;
        await shell.ViewModel.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.VisibleResultRows.Count == 4);
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            runspace.SelectedResultSortColumn = "Name";
            tabs.SelectedIndex = (int)RunspaceWorkspaceTab.ResultsExplorer;
        });
        await UiTestHost.WaitForAsync(() => FindRow(grouped, model => model is ResultTreeNodeViewModel { IsGroup: true }) is not null);
        Assert.Null(runspace.SelectedResultRow);
        Assert.Contains("Select a result", runspace.SelectedResultSummaryText, StringComparison.Ordinal);
        var groupRow = FindRow(grouped, model => model is ResultTreeNodeViewModel { IsGroup: true })!;
        await ClickAsync(shell.Window, groupRow);
        await UiTestHost.WaitForAsync(() => groupRow.IsSelected);
        await PressAsync(Key.Right, PhysicalKey.ArrowRight);
        var duplicate = await RowAsync(grouped, model => model is ResultTreeNodeViewModel { Row.OutputIndex: 3 });
        await ClickAsync(shell.Window, duplicate);
        await UiTestHost.WaitForAsync(() => duplicate.IsSelected && runspace.SelectedResultRow?.OutputIndex == 3 &&
            SameInspected(runspace.ResultRows[3]));
        Assert.Contains("dup", runspace.SelectedResultSummaryText, StringComparison.Ordinal);
        Assert.Contains(runspace.InspectorEntries, property => property.Name == "Count" && property.DisplayValue == "9");
        var oldPath = runspace.GroupedResultsTreeSource!.RowSelection!.SelectedIndex;

        await ToggleAsync(direction);
        await UiTestHost.WaitForAsync(() =>
            runspace.IsResultSortDescending && runspace.GroupedResultsTreeSource!.RowSelection!.SelectedIndex != oldPath &&
            FindRow(grouped, model => model is ResultTreeNodeViewModel { Row.OutputIndex: 3 })?.IsSelected == true);
        Assert.Equal(3, runspace.SelectedResultRow?.OutputIndex);
        Assert.True(SameInspected(runspace.ResultRows[3]));

        await ToggleAsync(mode);
        var root = await RowAsync(hierarchy, model => model is HierarchicalResultNodeViewModel { Name: "0" });
        await ClickAsync(shell.Window, root);
        await PressAsync(Key.Right, PhysicalKey.ArrowRight);
        var child = await RowAsync(hierarchy, model => model is HierarchicalResultNodeViewModel { Name: "Details" });
        var nested = Assert.IsType<HierarchicalResultNodeViewModel>(child.Model);
        await ClickAsync(shell.Window, child);
        await UiTestHost.WaitForAsync(() => child.IsSelected && SameInspected(nested.RawValue));
        Assert.Contains("Details", runspace.SelectedResultSummaryText, StringComparison.Ordinal);
        Assert.Contains(runspace.InspectorEntries, property => property.Name == "Owner" && property.DisplayValue == "alfa");

        await ToggleAsync(mode);
        await UiTestHost.WaitForAsync(() =>
            FindRow(grouped, model => model is ResultTreeNodeViewModel { Row.OutputIndex: 3 })?.IsSelected == true &&
            SameInspected(runspace.ResultRows[3]));
        Assert.Contains("dup", runspace.SelectedResultSummaryText, StringComparison.Ordinal);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(shell.Window, "results-selection-synchronized.png", shell.ContentRoot)));
        await ToggleAsync(mode);
        await UiTestHost.WaitForAsync(() =>
            FindRow(hierarchy, model => ReferenceEquals(model, nested))?.IsSelected == true &&
            SameInspected(nested.RawValue));

        Assert.False(direction.IsEffectivelyVisible);
        await Dispatcher.UIThread.InvokeAsync(() => runspace.IsResultSortDescending = false);
        await UiTestHost.WaitForAsync(() => !runspace.IsResultSortDescending &&
            FindRow(hierarchy, model => ReferenceEquals(model, nested))?.IsSelected == true &&
            SameInspected(nested.RawValue));

        runspace.CommandText = "$sink = 1";
        await shell.ViewModel.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.ResultRows.Count == 0 &&
            runspace.GroupedResultsTreeSource?.RowSelection?.SelectedItem is null &&
            !runspace.HierarchicalResultsTreeSource!.Items.Any());
        Assert.Null(runspace.SelectedHierarchicalResultNode);
        Assert.Null(runspace.SelectedResultRow);
        Assert.Null(picker.SelectedItem);
        Assert.Empty(runspace.InspectorEntries);

        bool SameInspected(object? expected) => ReferenceEquals(expected, runspace.CurrentInspectorRawValue) &&
            runspace.CurrentInspectorSnapshot is { IsPreview: false } &&
            picker.SelectedItem is InspectorTargetViewModel target && ReferenceEquals(expected, target.RawValue);

        async Task<TreeDataGridRow> RowAsync(TreeDataGrid grid, Func<object?, bool> match)
        {
            await UiTestHost.WaitForAsync(() => FindRow(grid, match) is not null);
            return FindRow(grid, match)!;
        }

        Task PressAsync(Key key, PhysicalKey physicalKey) => Dispatcher.UIThread.InvokeAsync(() =>
            shell.Window.KeyPress(key, RawInputModifiers.None, physicalKey, null)).GetTask();

        Task ToggleAsync(Control toggle) => Dispatcher.UIThread.InvokeAsync(() =>
        {
            Assert.True(toggle.Focus());
            shell.Window.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
            shell.Window.KeyRelease(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
        }).GetTask();
    }

    private static TreeDataGridRow? FindRow(TreeDataGrid grid, Func<object?, bool> match) =>
        grid.GetVisualDescendants().OfType<TreeDataGridRow>()
            .FirstOrDefault(row => row.IsEffectivelyVisible && row.Bounds.Height > 0 && match(row.Model));

    private static Task ClickAsync(Window window, TreeDataGridRow row) => Dispatcher.UIThread.InvokeAsync(() =>
    {
        var point = row.TranslatePoint(new Point(Math.Min(80, row.Bounds.Width / 2), row.Bounds.Height / 2), window)!.Value;
        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);
    }).GetTask();
}
