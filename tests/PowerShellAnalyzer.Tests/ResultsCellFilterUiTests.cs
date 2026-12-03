using System.Collections.Frozen;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Tests;

public sealed class ResultsCellFilterUiTests
{
    [AvaloniaFact]
    public async Task FiltersTheContextCellByTypedValueAndKeepsOtherRules()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var owner = shell.ViewModel;
        var runspace = Assert.Single(owner.Runspaces);
        runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.ResultsExplorer;
        runspace.SelectedResultGrouping = RunspaceTabViewModel.NoResultGrouping;
        runspace.CommandText = """
            [pscustomobject]@{ Relay = 'North relay'; Reading = 1; District = 'West' }
            [pscustomobject]@{ Relay = 'West relay'; Reading = '1'; District = 'West' }
            [pscustomobject]@{ Relay = 'South relay'; Reading = 1; District = 'East' }
            [pscustomobject]@{ Relay = 'Tide relay'; Reading = 2; District = 'West' }
            [pscustomobject]@{ Relay = 'Weather station'; Reading = 1; District = 'West' }
            """;
        await owner.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => owner.CanFilterGroupedResults(runspace) && runspace.VisibleResultRows.Count == 5);
        var projection = runspace.CachedResultProjection!;
        var capture = runspace.ResultHistory;
        var token = TestContext.Current.CancellationToken;
        var district = ResultColumnFacet.Read(projection, "District", token).Values.Single(value => value.Display == "West");
        Assert.True(await owner.SetGroupedResultFilterAsync(runspace, "relay",
            [new ResultColumnPredicate("District", new[] { district.Key }.ToFrozenSet())], () => true, token));
        var grid = UiTestHost.FindRequiredDescendant<TreeDataGrid>(shell.Window, "ResultsTreeGrid");

        var (_, keep) = await FindActionAsync(shell.Window, grid, "North relay", "Reading", "Keep Only This Value", keyboard: false);
        Click(keep);
        await UiTestHost.WaitForAsync(() => runspace.VisibleResultRows.Count == 1);
        Assert.Equal("North relay", Assert.Single(runspace.VisibleResultRows)["Relay"]);
        Assert.Equal("relay", runspace.GroupedFilter!.Query);
        Assert.Equal(2, runspace.GroupedFilter.Columns.Count);

        var (_, clear) = await FindActionAsync(shell.Window, grid, "North relay", "Reading", "Clear This Column Filter", keyboard: true);
        Click(clear);
        await UiTestHost.WaitForAsync(() => runspace.VisibleResultRows.Count == 3 && runspace.GroupedFilter?.Columns.Count == 1);

        var (_, exclude) = await FindActionAsync(shell.Window, grid, "North relay", "Reading", "Exclude This Value", keyboard: false);
        Click(exclude);
        await UiTestHost.WaitForAsync(() => runspace.VisibleResultRows.Count == 2);
        Assert.Equal(new[] { "West relay", "Tide relay" }, runspace.VisibleResultRows.Select(row => row["Relay"]));
        Assert.Same(projection, runspace.CachedResultProjection);
        Assert.Same(capture, runspace.ResultHistory);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(shell.Window, "results-typed-cell-filter.png", shell.ContentRoot)));

        var (retiredMenu, retired) = await FindActionAsync(shell.Window, grid, "West relay", "Reading", "Keep Only This Value", keyboard: false);
        var originalFilter = runspace.GroupedFilter;
        var old = grid.Source;
        runspace.SelectedResultSortColumn = "Relay";
        await UiTestHost.WaitForAsync(() => !ReferenceEquals(old, grid.Source) && !retiredMenu.IsOpen);
        Click(retired);
        Assert.Same(originalFilter, runspace.GroupedFilter);
    }

    [AvaloniaFact]
    public async Task ExclusionsWorkAboveTheChecklistLimitAndTheDialogCanResetThem()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (window, owner) = (shell.Window, shell.ViewModel);
        window.Width = 910;
        var runspace = Assert.Single(owner.Runspaces);
        runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.ResultsExplorer;
        runspace.SelectedResultGrouping = RunspaceTabViewModel.NoResultGrouping;
        runspace.CommandText = """
            foreach ($n in 1..540) {
                [pscustomobject]@{ Relay = 'Relay {0:000}' -f $n; Reading = $n; State = 'Ready' }
            }
            """;
        await owner.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => owner.CanFilterGroupedResults(runspace) && runspace.VisibleResultRows.Count == 540);
        var projection = runspace.CachedResultProjection!;
        var hierarchy = runspace.HierarchicalResultRoots;
        var token = TestContext.Current.CancellationToken;
        var grid = UiTestHost.FindRequiredDescendant<TreeDataGrid>(window, "ResultsTreeGrid");
        var range = ResultColumnRange.Parse(ResultRangeKind.Number, "1", "5").Range!;
        Assert.True(await owner.SetGroupedResultFilterAsync(runspace, "", [new ResultColumnPredicate("Reading", range)], () => true, token));
        var (_, exclude) = await FindActionAsync(window, grid, "Relay 002", "Reading", "Exclude This Value", keyboard: false);
        Click(exclude);
        await UiTestHost.WaitForAsync(() => runspace.VisibleResultRows.Count == 4);
        Assert.Equal(new[] { "1", "3", "4", "5" }, runspace.VisibleResultRows.Select(row => row["Reading"]));
        Assert.Equal(range, Assert.Single(runspace.GroupedFilter!.Columns).Range);

        var dialog = await OpenColumnsAsync();
        var model = (ResultColumnFiltersViewModel)dialog.DataContext!;
        await UiTestHost.WaitForAsync(() => model.CanEditRange && model.Notice.Contains("1 exact value excluded", StringComparison.Ordinal));
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(dialog, "results-cell-exclusion-with-range.png", shell.ContentRoot)));
        ClickButton(dialog.FindControl<Button>("FacetResetRangeColumn")!);
        ClickButton(dialog.FindControl<Button>("FacetApply")!);
        await UiTestHost.WaitForAsync(() => !dialog.IsVisible && runspace.VisibleResultRows.Count == 540);

        var (_, excludeOnly) = await FindActionAsync(window, grid, "Relay 001", "Reading", "Exclude This Value", keyboard: false);
        Click(excludeOnly);
        await UiTestHost.WaitForAsync(() => runspace.VisibleResultRows.Count == 539);
        dialog = await OpenColumnsAsync();
        model = (ResultColumnFiltersViewModel)dialog.DataContext!;
        await UiTestHost.WaitForAsync(() => model.CanChangeMode && model.Notice.StartsWith("1 exact value excluded", StringComparison.Ordinal));
        Assert.False(model.CanSelectValues);
        Assert.True(model.CanResetColumn);
        ClickButton(dialog.FindControl<Button>("FacetResetColumn")!);
        ClickButton(dialog.FindControl<Button>("FacetApply")!);
        await UiTestHost.WaitForAsync(() => !dialog.IsVisible && !runspace.HasGroupedResultFilter);
        Assert.Equal(540, runspace.VisibleResultRows.Count);
        Assert.Same(projection, runspace.CachedResultProjection);
        Assert.Same(hierarchy, runspace.HierarchicalResultRoots);

        async Task<ResultColumnFiltersWindow> OpenColumnsAsync()
        {
            var workspace = UiTestHost.FindRequiredDescendant<RunspaceWorkspaceView>(window);
            var button = workspace.FindControl<Button>("ResultFilterButton")!;
            var columns = workspace.FindControl<Button>("ResultColumnFiltersButton")!;
            button.Flyout!.ShowAt(button);
            await UiTestHost.WaitForAsync(() => button.Flyout.IsOpen && columns.IsEffectivelyEnabled);
            ClickButton(columns);
            await UiTestHost.WaitForAsync(() => window.OwnedWindows.OfType<ResultColumnFiltersWindow>().Any(item => item.IsVisible));
            return Assert.Single(window.OwnedWindows.OfType<ResultColumnFiltersWindow>(), item => item.IsVisible);
        }

        static void ClickButton(Button action) => action.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    private static async Task<(ContextMenu Menu, MenuItem Action)> FindActionAsync(Window window, TreeDataGrid grid,
        string relay, string column, string action, bool keyboard)
    {
        TreeDataGridRow? row = null;
        await UiTestHost.WaitForAsync(() => (row = grid.GetVisualDescendants().OfType<TreeDataGridRow>().FirstOrDefault(control =>
            control.IsEffectivelyVisible && control.Model is ResultTreeNodeViewModel { Row: { } capture } && capture["Relay"] == relay)) is not null);
        var columns = grid.Source!.Columns;
        var index = Enumerable.Range(0, columns.Count).Single(i => Equals(columns[i].Tag, column));
        await UiTestHost.WaitForAsync(() => row!.TryGetCell(index) is { Bounds.Width: > 0 });
        var cell = row!.TryGetCell(index)!;
        var point = cell.TranslatePoint(new Point(cell.Bounds.Width / 2, cell.Bounds.Height / 2), window)!.Value;
        var button = keyboard ? MouseButton.Left : MouseButton.Right;
        window.MouseDown(point, button);
        window.MouseUp(point, button);
        if (keyboard)
        {
            window.KeyPress(Key.F10, RawInputModifiers.Shift, PhysicalKey.F10, null);
            window.KeyRelease(Key.F10, RawInputModifiers.Shift, PhysicalKey.F10, null);
        }
        await UiTestHost.WaitForAsync(() => row.ContextMenu?.IsOpen == true);
        var menu = row.ContextMenu!;
        var group = Assert.Single(menu.Items.OfType<MenuItem>(), item => Equals(item.Header, "Filter This Column"));
        return (menu, Assert.Single(group.Items.OfType<MenuItem>(), item => Equals(item.Header, action)));
    }

    private static void Click(MenuItem action) => action.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
}
