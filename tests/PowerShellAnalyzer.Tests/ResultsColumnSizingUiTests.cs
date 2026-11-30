using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Models.TreeDataGrid;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.Tests;

public sealed class ResultsColumnSizingUiTests
{
    [AvaloniaTheory]
    [InlineData(false, 1240, 820)]
    [InlineData(true, 1080, 672)]
    public async Task PointerAndKeyboardSizesSurviveSortExecutionAndRunspaceSwitch(bool groupByType, int width, int height)
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        window.Width = width;
        window.Height = height;
        var vm = shell.ViewModel;
        var first = Assert.Single(vm.Runspaces);
        var workspace = UiTestHost.FindRequiredDescendant<RunspaceWorkspaceView>(window);
        var grid = workspace.FindControl<TreeDataGrid>("ResultsTreeGrid")!;
        var tree = workspace.FindControl<TreeDataGrid>("HierarchicalResultsTreeGrid")!;
        var tabs = workspace.FindControl<TabControl>("ResultTabControl")!;
        var grouping = groupByType ? RunspaceTabViewModel.TypeResultGrouping : RunspaceTabViewModel.NoResultGrouping;
        await RunAsync(first);
        await UiTestHost.WaitForAsync(() => Header(grid, "Name") is { Bounds.Width: > 0 } && double.IsFinite(Column(grid, "Name").ActualWidth));

        var gripPoint = ResizeGripPoint(grid, "Name");
        var defaultWidth = Column(grid, "Name").ActualWidth;
        window.MouseDown(gripPoint, MouseButton.Left);
        window.MouseMove(gripPoint + new Vector(24, 0), RawInputModifiers.LeftMouseButton);
        AssertAbsoluteDelta(24);
        window.MouseMove(gripPoint + new Vector(48, 0), RawInputModifiers.LeftMouseButton);
        window.MouseUp(gripPoint + new Vector(48, 0), MouseButton.Left);
        window.MouseMove(gripPoint + new Vector(72, 0));
        AssertAbsoluteDelta(48);
        var dragged = Column(grid, "Name").Width;

        var beta = Assert.Single(grid.GetVisualDescendants().OfType<TreeDataGridRow>(), row =>
            row.IsEffectivelyVisible && row.Model is ResultTreeNodeViewModel { Row: { } model } && model["Name"] == "Beta");
        Click(beta);
        await UiTestHost.WaitForAsync(() => first.SelectedResultRow?["Name"] == "Beta");
        var oldSource = grid.Source;
        first.SelectedResultSortColumn = "Score";
        await UiTestHost.WaitForAsync(() => !ReferenceEquals(grid.Source, oldSource) && Header(grid, "Name")?.Bounds.Width > 0);
        Assert.Equal(dragged, Column(grid, "Name").Width);
        Assert.Equal("Beta", first.SelectedResultRow?["Name"]);

        await ResizeWithKeysAsync(grid, "Name");
        var adjusted = Column(grid, "Name").Width;
        await RunAsync(first);
        Assert.Equal(adjusted, Column(grid, "Name").Width);
        var capture = groupByType ? "results-column-width-after-grouped-rerun.png" : "results-column-width-after-rerun.png";
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, capture, shell.ContentRoot)));

        await vm.NewRunspaceCommand.ExecuteAsync(null);
        var second = Assert.IsType<RunspaceTabViewModel>(vm.SelectedRunspace);
        Assert.NotSame(first, second);
        await RunAsync(second);
        Assert.True(Column(grid, "Name").Width.IsStar);
        await ResizeWithKeysAsync(grid, "Name");
        var secondWidth = Column(grid, "Name").Width;
        vm.SelectedRunspace = first;
        await UiTestHost.WaitForAsync(() => ReferenceEquals(grid.Source, first.GroupedResultsTreeSource) && grid.IsEffectivelyVisible);
        Assert.Equal(adjusted, Column(grid, "Name").Width);

        var autoFitPoint = ResizeGripPoint(grid, "Name");
        for (var click = 0; click < 2; click++)
        {
            window.MouseDown(autoFitPoint, MouseButton.Left);
            window.MouseUp(autoFitPoint, MouseButton.Left);
        }
        Assert.True(Column(grid, "Name").Width.IsAuto);
        PressAlt(Header(grid, "Name")!, Key.Home, PhysicalKey.Home);
        Assert.True(Column(grid, "Name").Width.IsStar);
        await RunAsync(first);
        Assert.True(Column(grid, "Name").Width.IsStar);
        first.IsHierarchicalResultsMode = true;
        await UiTestHost.WaitForAsync(() => tree.IsEffectivelyVisible && Header(tree, "Contents")?.Bounds.Width > 0);
        await ResizeWithKeysAsync(tree, "Contents");
        Click(window.FindControl<Button>("ResetLayoutToolbarButton")!);
        Assert.True(Column(tree, "Contents").Width.IsStar);

        vm.SelectedRunspace = second;
        await UiTestHost.WaitForAsync(() => ReferenceEquals(grid.Source, second.GroupedResultsTreeSource) && grid.IsEffectivelyVisible);
        Assert.Equal(secondWidth, Column(grid, "Name").Width);

        Point ResizeGripPoint(TreeDataGrid target, string name)
        {
            window.MouseMove(default); // Flush pending layout before translating the handle to window coordinates.
            var grip = Assert.Single(Header(target, name)!.GetVisualDescendants().OfType<Thumb>(),
                thumb => thumb.Name == "PART_Resizer");
            Assert.True(grip.IsEffectivelyVisible);
            var point = grip.TranslatePoint(new Point(grip.Bounds.Width / 2, grip.Bounds.Height / 2), window)!.Value;
            Assert.Contains(grip, ((Visual)window.InputHitTest(point)!).GetSelfAndVisualAncestors());
            return point;
        }

        void AssertAbsoluteDelta(double delta)
        {
            var resized = Column(grid, "Name").Width;
            Assert.True(resized.IsAbsolute);
            Assert.InRange(resized.Value - defaultWidth, delta - 0.5, delta + 0.5);
        }

        async Task RunAsync(RunspaceTabViewModel runspace)
        {
            var prior = runspace.GroupedResultsTreeSource;
            runspace.CommandText = "[pscustomobject]@{Name='Alpha';Score=20}; [pscustomobject]@{Name='Beta';Score=3}";
            await vm.RunCommandCommand.ExecuteAsync(null);
            await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.VisibleResultRows.Count == 2 &&
                !ReferenceEquals(prior, runspace.GroupedResultsTreeSource));
            tabs.SelectedIndex = (int)RunspaceWorkspaceTab.ResultsExplorer;
            runspace.SelectedResultGrouping = grouping;
            await UiTestHost.WaitForAsync(() => grid.IsEffectivelyVisible && runspace.GroupedResultsTreeSource is { } source &&
                ReferenceEquals(grid.Source, source) &&
                source.Items.All(node => groupByType ? node.GroupPath?.Column == "Type" : !node.IsGroup));
            if (groupByType)
            {
                runspace.GroupedResultsTreeSource!.Expand(0);
                await UiTestHost.WaitForAsync(() => grid.GetVisualDescendants().OfType<TreeDataGridRow>().Any(row =>
                    row.IsEffectivelyVisible && row.Model is ResultTreeNodeViewModel { Row: { } model } && model["Name"] == "Beta"));
            }
        }

        async Task ResizeWithKeysAsync(TreeDataGrid target, string name)
        {
            await UiTestHost.WaitForAsync(() => Header(target, name) is { Bounds.Width: > 0 } && double.IsFinite(Column(target, name).ActualWidth));
            var before = Column(target, name).ActualWidth;
            var columnIndex = Header(target, name)!.ColumnIndex;
            var cell = target.GetVisualDescendants().OfType<TreeDataGridCell>().First(candidate =>
                candidate.IsEffectivelyVisible && candidate.ColumnIndex == columnIndex);
            PressAlt(cell, Key.Right, PhysicalKey.ArrowRight);
            await UiTestHost.WaitForAsync(() => Column(target, name).Width.IsAbsolute && Column(target, name).ActualWidth >= before + 15);
            Assert.True(cell.IsFocused);
        }

        void PressAlt(Control target, Key key, PhysicalKey physicalKey)
        {
            Assert.True(target.Focus());
            window.KeyPress(key, RawInputModifiers.Alt, physicalKey, null);
            window.KeyRelease(key, RawInputModifiers.Alt, physicalKey, null);
        }

        void Click(Control target)
        {
            var point = target.TranslatePoint(new Point(Math.Min(70, target.Bounds.Width / 2), target.Bounds.Height / 2), window)!.Value;
            window.MouseDown(point, MouseButton.Left);
            window.MouseUp(point, MouseButton.Left);
        }
    }

    private static TreeDataGridColumnHeader? Header(TreeDataGrid grid, string name) => grid.GetVisualDescendants()
        .OfType<TreeDataGridColumnHeader>().FirstOrDefault(header => header.IsEffectivelyVisible && Equals(header.Header, name));

    private static IColumn Column(TreeDataGrid grid, string name) =>
        Assert.Single(grid.Source!.Columns, column => Equals(column.Header, name));
}
