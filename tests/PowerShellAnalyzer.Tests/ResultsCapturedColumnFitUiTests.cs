using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Models.TreeDataGrid;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.Tests;

public sealed class ResultsCapturedColumnFitUiTests
{
    [AvaloniaFact]
    public async Task FitAndResetVisibleWidthsPreserveTheGroupedCaptureAndHiddenPreference()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        window.Width = window.MinWidth;
        window.Height = 640;
        var vm = shell.ViewModel;
        var owner = Assert.Single(vm.Runspaces);
        var workspace = window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!;
        var grid = workspace.FindControl<TreeDataGrid>("ResultsTreeGrid")!;
        owner.SelectedWorkspaceTab = RunspaceWorkspaceTab.ResultsExplorer;
        owner.CommandText = """
            [pscustomobject]@{ Station='North'; Report='Ready'; Reading='12 V'; Hidden='north note' }
            [pscustomobject]@{ Station='South'; Report='Night watch requires a replacement amplifier'; Reading='28 V'; Hidden='south note' }
            """;
        await vm.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !owner.IsBusy && owner.VisibleResultRows.Count == 2);
        owner.SetResultGroupingKeys(["Station"]);
        var columns = owner.GroupedResultsTreeSource!.Columns;
        var hidden = new GridLength(221);
        columns.SetColumnWidth(Enumerable.Range(0, columns.Count).Single(i => Equals(columns[i].Tag, "Hidden")), hidden);
        vm.SetGroupedResultColumnVisible(owner, "Hidden", false);
        var source = owner.GroupedResultsTreeSource!;
        await UiTestHost.WaitForAsync(() => ReferenceEquals(grid.Source, source) && grid.IsEffectivelyVisible && grid.Bounds.Width > 0);
        source.Expand(new IndexPath(0));
        source.RowSelection!.SelectedIndex = new IndexPath(0, 0);
        var selected = source.RowSelection.SelectedItem;
        var inspection = owner.SelectedInspectorTarget;
        var order = Columns().Select(column => column.Tag).ToArray();
        var fit = await OpenFitAsync(window, grid, "Station", keyboard: true, label: "Fit Visible Columns");
        Click(fit);
        await UiTestHost.WaitForAsync(() => Columns().All(column => column.Width.IsAbsolute && double.IsFinite(column.ActualWidth)));
        Assert.Contains(Columns(), column => Equals(column.Tag, "Report") && column.Width.Value is > 195 and < 480);
        Assert.True(Columns().Sum(column => column.ActualWidth) > grid.Bounds.Width);
        AssertPreserved();

        window.Width = 1120;
        await UiTestHost.WaitForAsync(() => window.ClientSize.Width >= 1100);
        source.Expand(new IndexPath(1));
        var reportIndex = Enumerable.Range(0, Columns().Count).Single(i => Equals(Columns()[i].Tag, "Report"));
        TextBlock? longReport = null;
        await UiTestHost.WaitForAsync(() => (longReport = grid.GetVisualDescendants().OfType<TreeDataGridRow>()
            .FirstOrDefault(row => row.Model is ResultTreeNodeViewModel { Row: { } result } && result["Station"] == "South")?
            .TryGetCell(reportIndex)?.GetVisualDescendants().OfType<TextBlock>().FirstOrDefault(text => text.IsEffectivelyVisible))
            is { Bounds.Width: > 0 });
        Assert.False(Assert.Single(longReport!.TextLayout.TextLines).HasCollapsed);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "results-fit-visible-columns.png", shell.ContentRoot)));
        source.Collapse(new IndexPath(1));
        var reset = await OpenFitAsync(window, grid, "Station", keyboard: false, label: "Reset Visible Column Widths");
        Click(reset);
        await UiTestHost.WaitForAsync(() => Columns().All(column => column.Width.IsStar));
        AssertPreserved();
        vm.SetGroupedResultColumnVisible(owner, "Hidden", true);
        await UiTestHost.WaitForAsync(() => Columns().Any(column => Equals(column.Tag, "Hidden")));
        Assert.Equal(hidden, Columns().Single(column => Equals(column.Tag, "Hidden")).Width);

        IColumns Columns() => grid.Source!.Columns;

        void AssertPreserved()
        {
            Assert.Same(source, grid.Source);
            Assert.Same(selected, source.RowSelection.SelectedItem);
            Assert.Same(inspection, owner.SelectedInspectorTarget);
            Assert.False(source.Items.Skip(1).Single().IsGroupExpanded);
            Assert.Equal(order, Columns().Select(column => column.Tag));
            Assert.DoesNotContain(Columns(), column => Equals(column.Tag, "Hidden"));
        }
    }

    [AvaloniaFact]
    public async Task FitBatchYieldsByCellsEvenWithFewerThanThirtyTwoRowsAndHonorsManualResize()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var vm = shell.ViewModel;
        var owner = Assert.Single(vm.Runspaces);
        owner.SelectedWorkspaceTab = RunspaceWorkspaceTab.ResultsExplorer;
        var workspace = shell.Window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!;
        var grid = workspace.FindControl<TreeDataGrid>("ResultsTreeGrid")!;
        owner.CommandText = """
            1..16 | ForEach-Object { [pscustomobject]@{ Note="Reading $_"; Score=$_ } }
            [pscustomobject]@{ Note='The final relay requires a replacement amplifier before the morning pass'; Score=17 }
            """;
        await vm.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !owner.IsBusy && owner.VisibleResultRows.Count == 17);
        owner.SelectedResultGrouping = RunspaceTabViewModel.NoResultGrouping;
        await UiTestHost.WaitForAsync(() => ReferenceEquals(grid.Source, owner.GroupedResultsTreeSource));
        var columns = grid.Source!.Columns;
        var score = Enumerable.Range(0, columns.Count).Single(i => Equals(columns[i].Tag, "Score"));
        var note = columns.Single(column => Equals(column.Tag, "Note"));
        var fit = await OpenFitAsync(shell.Window, grid, "Note", keyboard: true, label: "Fit Visible Columns");
        fit.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Assert.True(note.Width.IsStar);
        var manual = new GridLength(181);
        columns.SetColumnWidth(score, manual);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Assert.Equal(manual, columns[score].Width);
        Assert.All(columns.Where(column => !ReferenceEquals(column, columns[score])), column => Assert.True(column.Width.IsStar));
        Click(await OpenFitAsync(shell.Window, grid, "Note", keyboard: true, label: "Fit Visible Columns"));
        await UiTestHost.WaitForAsync(() => note.Width.IsAbsolute);
        Assert.InRange(note.Width.Value, 240, 479);
    }

    [AvaloniaFact]
    public async Task FitsAFoldedValueWithoutChangingTheSourceSelectionOrExecution()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        window.Width = 1100;
        window.Height = 720;
        var vm = shell.ViewModel;
        var owner = Assert.Single(vm.Runspaces);
        var workspace = window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!;
        var grid = workspace.FindControl<TreeDataGrid>("ResultsTreeGrid")!;
        await PopulateAsync(owner);
        var source = owner.GroupedResultsTreeSource!;
        var initial = source.Items.ToArray();
        Assert.Equal(2, initial.Length);
        Assert.Equal(2, source.Rows.Count);
        source.RowSelection!.SelectedIndex = new IndexPath(0);
        var selected = source.RowSelection.SelectedItem;
        var inspection = owner.SelectedInspectorTarget;
        var history = owner.ResultHistory;
        var report = Column("Report");
        var station = Column("Station");
        var oldStationWidth = station.Width;
        var fit = await OpenFitAsync(window, grid, "Report", keyboard: true);
        Click(fit);
        await UiTestHost.WaitForAsync(() => report.Width.IsAbsolute);
        var fitted = report.Width;
        Assert.InRange(fitted.Value, 240, 479);
        Assert.Equal(oldStationWidth, station.Width);
        Assert.Same(source, owner.GroupedResultsTreeSource);
        Assert.Equal(initial, source.Items);
        Assert.Equal(2, source.Rows.Count);
        Assert.All(initial, node => Assert.False(node.IsGroupExpanded));
        Assert.Same(selected, source.RowSelection.SelectedItem);
        Assert.Same(inspection, owner.SelectedInspectorTarget);
        Assert.Same(history, owner.ResultHistory);

        source.Expand(new IndexPath(1));
        Assert.True(initial[1].IsGroupExpanded);
        vm.ToggleFileExplorerCommand.Execute(null);
        var reportIndex = Enumerable.Range(0, source.Columns.Count).Single(index => Equals(source.Columns[index].Tag, "Report"));
        TextBlock? value = null;
        await UiTestHost.WaitForAsync(() => (value = grid.GetVisualDescendants().OfType<TreeDataGridRow>().FirstOrDefault(row =>
                row.Model is ResultTreeNodeViewModel { Row: { } item } && item["Station"] == "South")?.TryGetCell(reportIndex)?
            .GetVisualDescendants().OfType<TextBlock>().FirstOrDefault(text => text.IsEffectivelyVisible)) is { Bounds.Width: > 0 } &&
            value.TranslatePoint(new Point(value.Bounds.Width, 0), grid) is { } edge && edge.X < grid.Bounds.Width);
        Assert.False(Assert.Single(value!.TextLayout.TextLines).HasCollapsed);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "results-fit-captured-column.png", shell.ContentRoot)));

        owner.SelectedResultSortColumn = "Station";
        await UiTestHost.WaitForAsync(() => !ReferenceEquals(grid.Source, source));
        Assert.Equal(fitted, Column("Report").Width);
        var clipped = await OpenFitAsync(window, grid, "Detail", keyboard: false);
        Click(clipped);
        await UiTestHost.WaitForAsync(() => Column("Detail").Width.IsAbsolute);
        Assert.Equal(480, Column("Detail").Width.Value);

        var old = await OpenFitAsync(window, grid, "Station", keyboard: true);
        var width = Column("Station").Width;
        await vm.NewRunspaceCommand.ExecuteAsync(null);
        var other = vm.SelectedRunspace!;
        await PopulateAsync(other);
        var otherWidth = Column("Station").Width;
        old.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Assert.Equal(otherWidth, Column("Station").Width);
        Assert.Equal(width, ((IColumns)owner.GroupedResultsTreeSource!.Columns).Single(column => Equals(column.Tag, "Station")).Width);

        async Task PopulateAsync(RunspaceTabViewModel runspace)
        {
            runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.ResultsExplorer;
            runspace.CommandText = """
                [pscustomobject]@{Station='North'; Report='Ready'; Detail='Nominal'}
                [pscustomobject]@{Station='South'; Report='Overnight uplink requires a replacement amplifier before the morning pass'; Detail=('W' * 2048)}
                """;
            await vm.RunCommandCommand.ExecuteAsync(null);
            await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.VisibleResultRows.Count == 2);
            runspace.SetResultGroupingKeys(["Station"]);
            await UiTestHost.WaitForAsync(() => ReferenceEquals(grid.Source, runspace.GroupedResultsTreeSource) && grid.IsEffectivelyVisible);
        }

        IColumn Column(string key) => grid.Source!.Columns.Single(column => Equals(column.Tag, key));
    }

    [AvaloniaFact]
    public async Task LongScanYieldsAndDoesNotReplaceAWidthSetWhileItWasMeasuring()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        window.Width = 1000;
        window.Height = 700;
        var vm = shell.ViewModel;
        var owner = Assert.Single(vm.Runspaces);
        var workspace = window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!;
        var grid = workspace.FindControl<TreeDataGrid>("ResultsTreeGrid")!;
        owner.SelectedWorkspaceTab = RunspaceWorkspaceTab.ResultsExplorer;
        owner.CommandText = """
            1..256 | ForEach-Object { [pscustomobject]@{ Note="Reading $_" } }
            [pscustomobject]@{ Note='The final relay requires a replacement amplifier before the morning pass' }
            """;
        await vm.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !owner.IsBusy && owner.VisibleResultRows.Count == 257);
        owner.SelectedResultGrouping = RunspaceTabViewModel.NoResultGrouping;
        await UiTestHost.WaitForAsync(() => ReferenceEquals(grid.Source, owner.GroupedResultsTreeSource));
        var source = grid.Source!;
        var index = Enumerable.Range(0, source.Columns.Count).Single(i => Equals(source.Columns[i].Tag, "Note"));
        var column = source.Columns[index];
        var fit = await OpenFitAsync(window, grid, "Note", keyboard: true);
        fit.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Assert.True(column.Width.IsStar);
        var manual = new GridLength(181);
        source.Columns.SetColumnWidth(index, manual);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Assert.Equal(manual, column.Width);

        var retry = await OpenFitAsync(window, grid, "Note", keyboard: true);
        Click(retry);
        await UiTestHost.WaitForAsync(() => column.Width != manual);
        Assert.InRange(column.Width.Value, 240, 479);
        Assert.Same(source, grid.Source);
    }

    private static async Task<MenuItem> OpenFitAsync(Window window, TreeDataGrid grid, string key, bool keyboard,
        string label = "Fit to Captured Values")
    {
        var current = grid.Source!;
        var index = Enumerable.Range(0, current.Columns.Count).Single(i => Equals(current.Columns[i].Tag, key));
        await UiTestHost.WaitForAsync(() => grid.ColumnHeadersPresenter?.Items == current.Columns);
        var header = Assert.IsType<TreeDataGridColumnHeader>(grid.ColumnHeadersPresenter!.BringIntoView(index));
        await UiTestHost.WaitForAsync(() => header.IsEffectivelyVisible && header.Bounds.Width > 0);
        if (keyboard)
        {
            Assert.True(header.Focus(NavigationMethod.Tab));
            window.KeyPress(Key.F10, RawInputModifiers.Shift, PhysicalKey.F10, null);
            window.KeyRelease(Key.F10, RawInputModifiers.Shift, PhysicalKey.F10, null);
        }
        else
        {
            Click(header, MouseButton.Right);
        }
        MenuItem? action = null;
        await UiTestHost.WaitForAsync(() => grid.ContextMenu is { IsOpen: true } menu &&
            (action = menu.Items.OfType<MenuItem>().SingleOrDefault(item => Equals(item.Header, label))) is
                { Bounds.Width: > 0, IsEnabled: true });
        return action!;
    }

    private static void Click(Control control, MouseButton button = MouseButton.Left)
    {
        var host = TopLevel.GetTopLevel(control)!;
        var point = control.TranslatePoint(new Point(Math.Min(48, control.Bounds.Width / 2), control.Bounds.Height / 2), host)!.Value;
        host.MouseDown(point, button);
        host.MouseUp(point, button);
    }
}
