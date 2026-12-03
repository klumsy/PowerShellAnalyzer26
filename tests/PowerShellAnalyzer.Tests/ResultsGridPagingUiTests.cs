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
