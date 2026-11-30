using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.Tests;

public sealed class ResultsColumnVisibilityUiTests
{
    [AvaloniaFact]
    public async Task HeaderMenuHidesColumnsWithoutChangingTheSelectedOutputOrUnderlyingProjection()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        var vm = shell.ViewModel;
        var first = Assert.Single(vm.Runspaces);
        var workspace = UiTestHost.FindRequiredDescendant<RunspaceWorkspaceView>(window);
        var grid = workspace.FindControl<TreeDataGrid>("ResultsTreeGrid")!;
        var toolbar = workspace.FindControl<Grid>("ResultsExplorerToolbar")!;
        window.SetSidebarPaneWidth(180);
        window.SetInspectorPaneWidth(220);
        first.SelectedWorkspaceTab = RunspaceWorkspaceTab.ResultsExplorer;
        await UiTestHost.WaitForAsync(() => toolbar.IsEffectivelyVisible && toolbar.Bounds.Width > 0);
        window.Width += 280 - toolbar.Bounds.Width;
        await UiTestHost.WaitForAsync(() => Math.Abs(toolbar.Bounds.Width - 280) <= 1);

        await LoadResultsAsync(first);
        var beforeSort = first.GroupedResultsTreeSource;
        first.SelectedResultSortColumn = "Score";
        await UiTestHost.WaitForAsync(() => !ReferenceEquals(first.GroupedResultsTreeSource, beforeSort) &&
            first.VisibleResultRows[0]["Name"] == "Beta");
        first.GroupedResultsTreeSource!.Expand(0);
        var beta = await FindBetaAsync();
        Click(beta);
        await UiTestHost.WaitForAsync(() => first.SelectedResultRow?["Name"] == "Beta");
        var selected = first.SelectedResultRow;
        var inspector = first.SelectedInspectorTarget;

        var typeHeader = await FindHeaderAsync("Type");
        Assert.True(typeHeader.Focus());
        window.KeyPress(Key.F10, RawInputModifiers.Shift, PhysicalKey.F10, null);
        await UiTestHost.WaitForAsync(() => grid.ContextMenu?.IsOpen == true);
        var menu = grid.ContextMenu!;
        Assert.All(menu.Items.OfType<MenuItem>().Where(item => item.ToggleType == MenuItemToggleType.CheckBox),
            item => Assert.True(item.IsChecked));
        await ClickMenuItemAsync(ColumnChoice(menu, "Type"));
        await UiTestHost.WaitForAsync(() => DisplayedColumns().FirstOrDefault() == "Name");
        Assert.True(menu.IsOpen);
        Assert.False(ColumnChoice(menu, "Type").IsChecked);
        Assert.Equal(RunspaceTabViewModel.TypeResultGrouping, first.SelectedResultGrouping);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "results-column-picker-280.png", shell.ContentRoot)));

        await ClickMenuItemAsync(ColumnChoice(menu, "Score"));
        await UiTestHost.WaitForAsync(() => DisplayedColumns().SequenceEqual(["Name"]));
        Assert.False(ColumnChoice(menu, "Name").IsEnabled);
        Assert.Same(selected, first.SelectedResultRow);
        Assert.Same(inspector, first.SelectedInspectorTarget);
        Assert.Equal("Score", first.SelectedResultSortColumn);
        Assert.Contains("Score", first.VisibleResultColumns);
        Assert.Equal("3", first.SelectedResultRow!["Score"]);
        menu.Close();

        beta = await FindBetaAsync();
        Assert.True(beta.TryGetCell(0)!.Focus());
        window.KeyPress(Key.C, RawInputModifiers.Control, PhysicalKey.C, null);
        Assert.Equal("Beta", await window.Clipboard!.TryGetTextAsync());

        await vm.NewRunspaceCommand.ExecuteAsync(null);
        var second = Assert.IsType<RunspaceTabViewModel>(vm.SelectedRunspace);
        await LoadResultsAsync(second);
        Assert.Equal(["Type", "Name", "Score"], DisplayedColumns());
        vm.SelectedRunspace = first;
        await LoadResultsAsync(first);
        Assert.Equal(["Name"], DisplayedColumns());

        var nameHeader = await FindHeaderAsync("Name");
        Click(nameHeader, MouseButton.Right);
        await UiTestHost.WaitForAsync(() => grid.ContextMenu?.IsOpen == true);
        var restore = Assert.Single(grid.ContextMenu!.Items.OfType<MenuItem>(), item => Equals(item.Header, "Show All Columns"));
        await ClickMenuItemAsync(restore);
        await UiTestHost.WaitForAsync(() => DisplayedColumns().SequenceEqual(["Type", "Name", "Score"]));

        async Task LoadResultsAsync(RunspaceTabViewModel runspace)
        {
            var prior = runspace.GroupedResultsTreeSource;
            runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.ResultsExplorer;
            runspace.CommandText = "[pscustomobject]@{Name='Alpha';Score=20}; [pscustomobject]@{Name='Beta';Score=3}";
            await vm.RunCommandCommand.ExecuteAsync(null);
            await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.VisibleResultRows.Count == 2 &&
                !ReferenceEquals(prior, runspace.GroupedResultsTreeSource) && ReferenceEquals(grid.Source, runspace.GroupedResultsTreeSource));
            window.MouseMove(default);
        }

        string[] DisplayedColumns() => grid.Source?.Columns.Select(column => Assert.IsType<string>(column.Header)).ToArray() ?? [];

        async Task<TreeDataGridRow> FindBetaAsync()
        {
            TreeDataGridRow? row = null;
            await UiTestHost.WaitForAsync(() => (row = grid.GetVisualDescendants().OfType<TreeDataGridRow>().FirstOrDefault(item =>
                item.IsEffectivelyVisible && item.Model is ResultTreeNodeViewModel { Row: { } model } && model["Name"] == "Beta")) is not null);
            return row!;
        }

        async Task<TreeDataGridColumnHeader> FindHeaderAsync(string name)
        {
            TreeDataGridColumnHeader? header = null;
            await UiTestHost.WaitForAsync(() => (header = grid.GetVisualDescendants().OfType<TreeDataGridColumnHeader>()
                .FirstOrDefault(item => item.IsEffectivelyVisible && item.Bounds.Width > 0 && Equals(item.Header, name))) is not null);
            return header!;
        }

        async Task ClickMenuItemAsync(MenuItem item)
        {
            await UiTestHost.WaitForAsync(() => item.IsEffectivelyVisible && item.Bounds.Width > 0);
            Click(item);
        }

        static MenuItem ColumnChoice(ContextMenu menu, string name) => Assert.Single(menu.Items.OfType<MenuItem>(),
            item => AutomationProperties.GetName(item) == name);

        static void Click(Control target, MouseButton button = MouseButton.Left)
        {
            var root = TopLevel.GetTopLevel(target)!;
            var point = target.TranslatePoint(new Point(Math.Min(48, target.Bounds.Width / 2), target.Bounds.Height / 2), root)!.Value;
            root.MouseDown(point, button);
            root.MouseUp(point, button);
        }
    }
}
