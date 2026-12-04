using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.Tests;

public sealed class ResultsGridPagingUiTests
{
    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OverflowingResultsKeepTheirLastRowAboveTheHorizontalScrollbar(bool hierarchy)
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (window, vm) = (shell.Window, shell.ViewModel);
        window.Width = 980;
        window.Height = window.MinHeight;
        var runspace = vm.SelectedRunspace!;
        runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.ResultsExplorer;
        runspace.SelectedResultGrouping = RunspaceTabViewModel.NoResultGrouping;
        runspace.IsHierarchicalResultsMode = hierarchy;
        var view = window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!;
        var grid = view.FindControl<TreeDataGrid>(hierarchy ? "HierarchicalResultsTreeGrid" : "ResultsTreeGrid")!;
        runspace.CommandText = "1..60 | ForEach-Object { [pscustomobject]@{ Relay = ('Relay {0:D2}' -f $_); Signal = -$_ } }";
        await vm.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && grid.Rows?.Count == 60 && grid.RowsPresenter is not null);
        var columns = grid.Source!.Columns;
        var originalWidth = columns[0].Width;
        columns.SetColumnWidth(0, new GridLength(700));
        var scroll = UiTestHost.FindRequiredDescendant<ScrollViewer>(grid, "PART_ScrollViewer");
        var viewport = UiTestHost.FindRequiredDescendant<ScrollContentPresenter>(scroll, "PART_ContentPresenter");
        var horizontal = UiTestHost.FindRequiredDescendant<ScrollBar>(scroll, "PART_HorizontalScrollBar");
        var vertical = UiTestHost.FindRequiredDescendant<ScrollBar>(scroll, "PART_VerticalScrollBar");
        await UiTestHost.WaitForAsync(() => horizontal.IsEffectivelyVisible && horizontal.Bounds.Height > 0 &&
            vertical.IsEffectivelyVisible && vertical.Bounds.Width > 0 && grid.TryGetRow(0)?.TryGetCell(0) is { Bounds.Height: > 0 });

        Assert.True(grid.TryGetRow(0)!.TryGetCell(0)!.Focus());
        window.KeyPress(Key.End, RawInputModifiers.Control, PhysicalKey.End, null);
        window.KeyRelease(Key.End, RawInputModifiers.Control, PhysicalKey.End, null);
        await UiTestHost.WaitForAsync(() => grid.RowSelection?.SelectedIndex == new IndexPath(59) &&
            grid.TryGetRow(59) is { Bounds.Height: > 0 } row && row.TranslatePoint(default, viewport) is { Y: >= -0.5 } position &&
            position.Y + row.Bounds.Height <= viewport.Bounds.Height + 0.5);
        _ = await UiTestHost.CaptureAsync(window, $"results-scroll-track-{(hierarchy ? "hierarchy" : "grouped")}.png", shell.ContentRoot);
        var last = grid.TryGetRow(59)!;
        var viewportBottom = viewport.TranslatePoint(new Point(0, viewport.Bounds.Height), scroll)!.Value.Y;
        var viewportRight = viewport.TranslatePoint(new Point(viewport.Bounds.Width, 0), scroll)!.Value.X;
        var trackTop = horizontal.TranslatePoint(default, scroll)!.Value.Y;
        var trackLeft = vertical.TranslatePoint(default, scroll)!.Value.X;
        Assert.True(viewportBottom <= trackTop + 0.5, $"Results viewport bottom {viewportBottom} overlaps track top {trackTop}.");
        Assert.True(viewportRight <= trackLeft + 0.5, $"Results viewport right {viewportRight} overlaps track left {trackLeft}.");
        var lastBottom = last.TranslatePoint(new Point(0, last.Bounds.Height), scroll)!.Value.Y;
        Assert.True(lastBottom >= trackTop - 1 && lastBottom <= trackTop + 0.5,
            $"Last row ends at {lastBottom}, track starts at {trackTop}, offset {scroll.Offset}, extent {scroll.Extent}, viewport {scroll.Viewport}.");

        columns.SetColumnWidth(0, originalWidth);
        window.Width = 1500;
        await UiTestHost.WaitForAsync(() => viewport.Bounds.Width > 800);
        _ = await UiTestHost.CaptureAsync(window, $"results-scroll-track-fit-{(hierarchy ? "hierarchy" : "grouped")}.png", shell.ContentRoot);
        Assert.False(horizontal.IsEffectivelyVisible, $"A horizontal track appeared for widths " +
            $"{string.Join(", ", columns.Select(column => $"{column.Width}:{column.ActualWidth}"))}, extent {scroll.Extent}, viewport {scroll.Viewport}.");
        Assert.True(vertical.IsEffectivelyVisible);
    }

    [AvaloniaFact]
    public async Task HierarchyPagingRespectsSelectionVetoAndDoesNotActivateTheLoadMoreRow()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (window, vm) = (shell.Window, shell.ViewModel);
        window.Width = window.MinWidth;
        window.Height = 690;
        var owner = vm.SelectedRunspace!;
        var workspace = window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!;
        var grid = workspace.FindControl<TreeDataGrid>("HierarchicalResultsTreeGrid")!;
        owner.SelectedWorkspaceTab = RunspaceWorkspaceTab.ResultsExplorer;
        owner.IsHierarchicalResultsMode = true;
        owner.CommandText = "$map=[ordered]@{}; 0..59 | ForEach-Object { $map[('relay-{0:D2}' -f $_)] = $_ }; $map";
        await vm.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !owner.IsBusy && owner.HierarchicalResultRoots.Count == 1);
        var execution = owner.LatestExecutionRequestId;
        var source = owner.HierarchicalResultsTreeSource!;
        var root = Assert.Single(owner.HierarchicalResultRoots);
        source.Expand(new IndexPath(0));
        await UiTestHost.WaitForAsync(() => root.Children is { Count: 25 } && root.Children[^1].IsContinuation &&
            grid.TryGetRow(0)?.TryGetCell(0) is { Bounds.Height: > 0 });
        source.RowSelection!.SelectedIndex = new IndexPath(0);
        var first = grid.TryGetRow(0)!.TryGetCell(0)!;
        Assert.True(first.Focus());
        var vetoes = 0;
        void Veto(object? sender, System.ComponentModel.CancelEventArgs e) { vetoes++; e.Cancel = true; }
        grid.SelectionChanging += Veto;
        Press(Key.End, PhysicalKey.End, RawInputModifiers.Control);
        grid.SelectionChanging -= Veto;
        Assert.Equal(1, vetoes);
        Assert.True(first.IsFocused);
        Assert.Same(root, source.RowSelection.SelectedItem);

        Press(Key.End, PhysicalKey.End, RawInputModifiers.Control);
        var more = root.Children[^1];
        Assert.Same(more, source.RowSelection.SelectedItem);
        Assert.False(more.IsLoadingPage);
        Assert.Equal(25, root.Children.Count);
        Press(Key.PageUp, PhysicalKey.PageUp);
        await UiTestHost.WaitForAsync(() => source.RowSelection.SelectedItem is { IsContinuation: false } item &&
            ReferenceEquals(owner.CurrentInspectorRawValue, item.RawValue));
        Assert.Equal(25, root.Children.Count);
        Press(Key.End, PhysicalKey.End, RawInputModifiers.Control);
        Assert.Same(more, source.RowSelection.SelectedItem);
        Press(Key.Enter, PhysicalKey.Enter);
        await UiTestHost.WaitForAsync(() => root.Children.Count == 49 && root.Children[24].Name == "relay-24");
        Assert.Equal(execution, owner.LatestExecutionRequestId);

        void Press(Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None)
        {
            window.KeyPress(key, modifiers, physical, null);
            window.KeyRelease(key, modifiers, physical, null);
        }
    }

    [AvaloniaFact]
    public async Task LargeGroupedGridPagesAtItsActualHeightAndInspectsTheExactFocusedOutput()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (window, vm) = (shell.Window, shell.ViewModel);
        window.Width = 1080;
        window.Height = window.MinHeight;
        var owner = vm.SelectedRunspace!;
        var workspace = window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!;
        var grid = workspace.FindControl<TreeDataGrid>("ResultsTreeGrid")!;
        owner.SelectedWorkspaceTab = RunspaceWorkspaceTab.ResultsExplorer;
        owner.CommandText = """
            for ($i = 0; $i -lt 3600; $i++) {
                $zone = if ($i -lt 1200) { 'Harbor' } elseif ($i -lt 2400) { 'Island' } else { 'Ridge' }
                [pscustomobject]@{ Zone = $zone; Relay = ('Station {0:D4}' -f $i); SignalDb = -($i + 20) }
            }
            """;
        await vm.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !owner.IsBusy && !owner.IsGroupedResultsUpdating && owner.VisibleResultRows.Count == 3600);
        owner.SelectedResultSortColumn = "Relay";
        owner.SelectedResultGrouping = "Zone";
        await UiTestHost.WaitForAsync(() => !owner.IsGroupedResultsUpdating && owner.GroupedResultsTreeSource is { } input &&
            ReferenceEquals(grid.Source, input) && input.Items.Count() == 3);
        var source = owner.GroupedResultsTreeSource!;
        source.Expand(new IndexPath(0));
        source.RowSelection!.SelectedIndex = new IndexPath(0, 0);
        var column = Enumerable.Range(0, source.Columns.Count).Single(i => Equals(source.Columns[i].Tag, "Relay"));
        Assert.True(column > 0);
        await UiTestHost.WaitForAsync(() => grid.TryGetRow(1)?.TryGetCell(column) is { Bounds.Height: > 0 });
        Assert.True(grid.TryGetRow(1)!.TryGetCell(column)!.Focus());
        var compact = await PageAsync(Key.PageDown, PhysicalKey.PageDown, 1);
        Assert.InRange(compact, 1, 16);
        window.Height = 795;
        await UiTestHost.WaitForAsync(() => Math.Abs(window.Bounds.Height - 795) <= 1 && Viewport().Bounds.Height > 180);
        var wide = await PageAsync(Key.PageDown, PhysicalKey.PageDown, 1);
        Assert.True(wide > compact);
        Assert.Equal(wide, await PageAsync(Key.PageUp, PhysicalKey.PageUp, -1));

        Press(Key.End, PhysicalKey.End, RawInputModifiers.Control);
        await UiTestHost.WaitForAsync(() => source.RowSelection.SelectedIndex == new IndexPath(2));
        Assert.False(source.Items.ElementAt(1).IsGroupExpanded);
        Assert.False(source.Items.ElementAt(2).IsGroupExpanded);
        Press(Key.Right, PhysicalKey.ArrowRight);
        await UiTestHost.WaitForAsync(() => source.Items.ElementAt(2).IsGroupExpanded);
        Press(Key.End, PhysicalKey.End, RawInputModifiers.Control);
        await UiTestHost.WaitForAsync(() => owner.SelectedResultRow?.OutputIndex == 3599 &&
            ReferenceEquals(owner.CurrentInspectorRawValue, owner.ResultRows[3599]));
        Assert.Equal("Station 3599", owner.SelectedResultRow!["Relay"]);
        Press(Key.C, PhysicalKey.C, RawInputModifiers.Control | RawInputModifiers.Shift);
        Assert.Equal("Station 3599", await window.Clipboard!.TryGetTextAsync());
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "results-keyboard-large-grid.png", shell.ContentRoot)));

        Press(Key.Home, PhysicalKey.Home, RawInputModifiers.Control);
        await UiTestHost.WaitForAsync(() => source.RowSelection.SelectedIndex == new IndexPath(0));
        Assert.False(source.Items.ElementAt(1).IsGroupExpanded);
        Assert.Same(source, owner.GroupedResultsTreeSource);
        Assert.Equal(3600, owner.ResultRows.Count);

        ScrollContentPresenter Viewport() => grid.RowsPresenter!.FindAncestorOfType<ScrollContentPresenter>()!;

        async Task<int> PageAsync(Key key, PhysicalKey physical, int direction)
        {
            var before = FocusedCell();
            Assert.Equal(column, before.ColumnIndex);
            Assert.True(grid.TryGetRow(before, out var row));
            var start = row.RowIndex;
            var stride = Math.Max(1, (int)(Viewport().Bounds.Height / row.Bounds.Height) - 1);
            var expected = start + direction * stride;
            Press(key, physical);
            await UiTestHost.WaitForAsync(() => source.Rows.ModelIndexToRowIndex(source.RowSelection.SelectedIndex) == expected &&
                owner.SelectedResultRow?.OutputIndex == expected - 1 &&
                ReferenceEquals(owner.CurrentInspectorRawValue, owner.ResultRows[expected - 1]), timeoutMs: 2000);
            Assert.Equal(column, FocusedCell().ColumnIndex);
            Assert.True(grid.TryGetRow(FocusedCell(), out var landing));
            Assert.Equal(expected, landing.RowIndex);
            await UiTestHost.WaitForAsync(() => landing.TranslatePoint(default, Viewport()) is { Y: >= -1 } visible &&
                visible.Y + landing.Bounds.Height <= Viewport().Bounds.Height + 1);
            return stride;
        }

        TreeDataGridCell FocusedCell() => Assert.IsAssignableFrom<TreeDataGridCell>(window.FocusManager!.GetFocusedElement());
        void Press(Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None)
        {
            window.KeyPress(key, modifiers, physical, null);
            window.KeyRelease(key, modifiers, physical, null);
        }
    }
}
