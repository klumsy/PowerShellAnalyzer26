using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Models.TreeDataGrid;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.Tests;

public sealed class ResultsHierarchyViewportUiTests
{
    [AvaloniaFact]
    public async Task CaptionsFollowTheViewportAcrossPagingAndResetRatherThanSelection()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        window.Width = window.MinWidth;
        window.Height = 840;
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.ResultsExplorer;
        runspace.IsHierarchicalResultsMode = true;
        runspace.CommandText = """
            $map = [ordered]@{}
            0..47 | ForEach-Object { $map[('key-{0:D2}' -f $_)] = $_ }
            $map
            ,(0..47)
            """;
        await shell.ViewModel.RunCommandCommand.ExecuteAsync(null);
        var grid = UiTestHost.FindRequiredDescendant<TreeDataGrid>(window, "HierarchicalResultsTreeGrid");
        var scroll = UiTestHost.FindRequiredDescendant<ScrollViewer>(grid, "PART_ScrollViewer");
        var viewport = UiTestHost.FindRequiredDescendant<ScrollContentPresenter>(scroll);
        var source = runspace.HierarchicalResultsTreeSource!;
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.HierarchicalResultRoots.Count == 2 &&
            scroll.Viewport.Width is > 240 and < 281);
        var columns = ((IColumns)source.Columns).ToArray();
        var map = runspace.HierarchicalResultRoots[0];
        var list = runspace.HierarchicalResultRoots[1];
        source.Expand(new IndexPath(0));
        source.Expand(new IndexPath(1));
        await UiTestHost.WaitForAsync(() => map.Children.LastOrDefault()?.IsContinuation == true &&
            list.Children.LastOrDefault()?.IsContinuation == true);

        var selection = source.RowSelection!;
        var listPath = new IndexPath(1, 18);
        await ShowRowAsync(listPath);
        selection.SelectedIndex = listPath;
        await ExpectCaptionsAsync("Index", "Class", "Contents");
        var selected = selection.SelectedItem;
        Assert.Same(list.Children[18], selected);
        var toolbar = UiTestHost.FindRequiredDescendant<ToggleButton>(window, "ResultHierarchicalToggle");
        Assert.True(toolbar.Focus());

        // The map's own Key/Value heading is above the viewport, and the selection remains in the list.
        await ShowRowAsync(new IndexPath(0, 18));
        await ExpectCaptionsAsync("Key", "Value", "");
        Assert.Equal("Key", AutomationProperties.GetName(Header(0)!));
        Assert.Equal("Value", AutomationProperties.GetName(Header(1)!));
        Assert.Equal("Value (continued)", AutomationProperties.GetName(Header(2)!));
        Assert.Same(selected, selection.SelectedItem);
        Assert.True(toolbar.IsFocused);

        var next = await ShowRowAsync(new IndexPath(0, 24));
        Click(UiTestHost.FindRequiredDescendant<Button>(next, "HierarchyLoadMoreButton"));
        await UiTestHost.WaitForAsync(() => map.Children.Count == 48);
        await ShowRowAsync(new IndexPath(0, 35));
        await ExpectCaptionsAsync("Key", "Value", "");
        Assert.Same(selected, selection.SelectedItem);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "results-hierarchy-viewport-headings-280.png", shell.ContentRoot)));

        // Scroll directly between branches while keeping a user-set horizontal offset.
        source.Columns.SetColumnWidth(0, new GridLength(155));
        source.Columns.SetColumnWidth(2, new GridLength(180));
        await UiTestHost.WaitForAsync(() => scroll.Extent.Width - scroll.Viewport.Width > 32);
        scroll.Offset = new Vector(32, scroll.Offset.Y);
        await UiTestHost.WaitForAsync(() => Math.Abs(scroll.Offset.X - 32) < 0.5);
        var beforeScroll = scroll.Offset.Y;
        window.MouseWheel(ToWindow(viewport), new Vector(0, -1));
        await UiTestHost.WaitForAsync(() => scroll.Offset.Y > beforeScroll);
        await ExpectCaptionsAsync("Key", "Value", "");
        Assert.InRange(scroll.Offset.X, 31.5, 32.5);

        scroll.Offset = new Vector(scroll.Offset.X, scroll.Extent.Height - scroll.Viewport.Height);
        await ExpectCaptionsAsync("Index", "Class", "Contents");
        Assert.InRange(scroll.Offset.X, 31.5, 32.5);
        Assert.Same(selected, selection.SelectedItem);
        Assert.Equal(columns, (IColumns)source.Columns);
        Assert.Equal(new GridLength(180), source.Columns[2].Width);
        await ShowRowAsync(new IndexPath(0, 35));
        await ExpectCaptionsAsync("Key", "Value", "");

        runspace.CommandText = "'new output'";
        await shell.ViewModel.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.HierarchicalResultRoots is
            [{ Contents: "new output" }]);
        await ExpectCaptionsAsync("Index", "Class", "Contents");
        Assert.Same(source, grid.Source);
        Assert.Equal(columns, (IColumns)source.Columns);

        async Task<TreeDataGridRow> ShowRowAsync(IndexPath path)
        {
            var index = source.Rows.ModelIndexToRowIndex(path);
            Assert.True(index >= 0);
            grid.RowsPresenter!.BringIntoView(index);
            TreeDataGridRow? row = null;
            await UiTestHost.WaitForAsync(() => (row = grid.TryGetRow(index)) is { IsEffectivelyVisible: true } &&
                source.TryGetModelAt(path, out var model) && ReferenceEquals(row.Model, model) &&
                row.TranslatePoint(default, viewport) is { Y: var y } && y < viewport.Bounds.Height && y + row.Bounds.Height > 0);
            return row!;
        }

        async Task ExpectCaptionsAsync(params string[] expected)
        {
            await UiTestHost.WaitForAsync(() => expected.Select((_, i) => Header(i)?.GetVisualDescendants()
                .OfType<TextBlock>().FirstOrDefault(text => text.Name == "HierarchyViewportHeaderText")?.Text).SequenceEqual(expected));
        }

        TreeDataGridColumnHeader? Header(int index) => grid.ColumnHeadersPresenter?.TryGetElement(index) as TreeDataGridColumnHeader;

        Point ToWindow(Control control) =>
            control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;

        void Click(Control control)
        {
            var point = ToWindow(control);
            window.MouseDown(point, MouseButton.Left);
            window.MouseUp(point, MouseButton.Left);
        }
    }
}
