using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Input.Raw;
using Avalonia.Layout;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.Tests;

public sealed class ResultsHierarchyShapeUiTests
{
    [AvaloniaFact]
    public async Task ExpandedMapsAndListsUseTheirOwnHeadingAndCellLayoutInOneTree()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        window.Width = window.MinWidth;
        window.Height = 840;
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.ResultsExplorer;
        runspace.IsHierarchicalResultsMode = true;
        runspace.CommandText = "[ordered]@{ '0' = ,([ordered]@{ Mode = 'preview'; Retries = 5 }); Generation = 2 }";
        await shell.ViewModel.RunCommandCommand.ExecuteAsync(null);
        var grid = UiTestHost.FindRequiredDescendant<TreeDataGrid>(window, "HierarchicalResultsTreeGrid");
        var scroll = UiTestHost.FindRequiredDescendant<ScrollViewer>(grid, "PART_ScrollViewer");
        var viewport = UiTestHost.FindRequiredDescendant<ScrollContentPresenter>(scroll);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.HierarchicalResultRoots.Count == 1 &&
            scroll.Viewport.Width is > 240 and < 281);
        var source = runspace.HierarchicalResultsTreeSource!;
        var root = await WaitForRowAsync(new IndexPath(0));
        Assert.Empty(Headings(root));
        Expand(root);

        var keyZero = await WaitForRowAsync(new IndexPath(0, 0));
        Assert.Equal(ResultHierarchyRowShape.Dictionary, ((HierarchicalResultNodeViewModel)keyZero.Model!).Shape);
        Assert.Equal("0", Text(keyZero, "HierarchyNameText").Text);
        Assert.Equal(["Key", "Value"], Headings(keyZero).Select(text => text.Text));
        AssertKeyValueGeometry(keyZero);
        var sibling = await WaitForRowAsync(new IndexPath(0, 1));
        Assert.Empty(Headings(sibling));
        AssertKeyValueGeometry(sibling);

        Expand(keyZero);
        var indexZero = await WaitForRowAsync(new IndexPath(0, 0, 0));
        Assert.Equal(ResultHierarchyRowShape.Sequence, ((HierarchicalResultNodeViewModel)indexZero.Model!).Shape);
        Assert.Equal("0", Text(indexZero, "HierarchyNameText").Text);
        Assert.Equal(["Index", "Class", "Contents"], Headings(indexZero).Select(text => text.Text));
        var indexValue = Text(indexZero, "HierarchyContentsText");
        Assert.Equal("[2 items]", indexValue.Text);
        Assert.True(InViewport(indexZero.TryGetCell(2)!).Width > 0);
        Assert.InRange(InViewport(indexZero.TryGetCell(1)!).Right - InViewport(indexZero.TryGetCell(2)!).Left, -1, 1);

        Expand(indexZero);
        var leaf = await WaitForRowAsync(new IndexPath(0, 0, 0, 0));
        Assert.Equal(["Key", "Value"], Headings(leaf).Select(text => text.Text));
        AssertKeyValueGeometry(leaf);
        Assert.Equal("Mode", Text(leaf, "HierarchyNameText").Text);
        var leafValue = Text(leaf, "HierarchyMiddleText");
        Assert.Equal("preview", leafValue.Text);
        Click(leafValue);
        await UiTestHost.WaitForAsync(() => ReferenceEquals(runspace.SelectedHierarchicalResultNode, leaf.Model) &&
            ReferenceEquals(runspace.CurrentInspectorRawValue, ((HierarchicalResultNodeViewModel)leaf.Model!).RawValue));
        window.KeyPress(Key.C, RawInputModifiers.Control, PhysicalKey.C, null);
        Assert.Equal("Mode\tpreview", await window.Clipboard!.TryGetTextAsync());
        window.KeyPress(Key.C, RawInputModifiers.Control | RawInputModifiers.Shift, PhysicalKey.C, null);
        Assert.Equal("preview", await window.Clipboard!.TryGetTextAsync());
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "results-hierarchy-branch-columns-280.png", shell.ContentRoot)));

        // The Value span remains realized when horizontally scrolled beyond the Class-sized slot.
        source.Columns.SetColumnWidth(0, new GridLength(210));
        source.Columns.SetColumnWidth(1, new GridLength(104));
        source.Columns.SetColumnWidth(2, new GridLength(280));
        await UiTestHost.WaitForAsync(() => scroll.Extent.Width - scroll.Viewport.Width > 314 &&
            leaf.TryGetCell(1) is { Bounds.Width: > 380 });
        var horizontal = scroll.GetVisualDescendants().OfType<ScrollBar>().Single(bar => bar.Orientation == Orientation.Horizontal);
        window.MouseMove(ToWindow(horizontal));
        var thumb = Assert.Single(horizontal.GetVisualDescendants().OfType<Thumb>(), item => item.IsEffectivelyVisible);
        var start = ToWindow(thumb);
        var end = start + new Vector(horizontal.Bounds.Width, 0);
        window.MouseDown(start, MouseButton.Left);
        window.MouseMove(end, RawInputModifiers.LeftMouseButton);
        window.MouseUp(end, MouseButton.Left);
        await UiTestHost.WaitForAsync(() => scroll.Offset.X > 314 && leaf.TryGetCell(1) is { Bounds.Width: > 380 });
        var headerScroll = UiTestHost.FindRequiredDescendant<ScrollViewer>(grid, "PART_HeaderScrollViewer");
        Assert.InRange(scroll.Offset.X - headerScroll.Offset.X, -1, 1);
        Assert.True(InViewport(leaf.TryGetCell(1)!).Right >= scroll.Viewport.Width - 1);
        Assert.Same(leaf.Model, runspace.SelectedHierarchicalResultNode);

        // Hit the visible part of the span beyond the entire nominal Class column.
        var point = viewport.TranslatePoint(new Point(40, InViewport(leaf.TryGetCell(1)!).Center.Y), window)!.Value;
        window.MouseDown(point, MouseButton.Right);
        window.MouseUp(point, MouseButton.Right);
        await UiTestHost.WaitForAsync(() => leaf.ContextMenu?.IsOpen == true);
        var menu = leaf.ContextMenu!;
        var item = Assert.Single(menu.Items.OfType<MenuItem>(), action => Equals(action.Header, "Copy Cell"));
        var popup = Assert.IsAssignableFrom<TopLevel>(TopLevel.GetTopLevel(item));
        await UiTestHost.WaitForAsync(() => item.Bounds.Height > 0);
        var itemPoint = item.TranslatePoint(new Point(item.Bounds.Width / 2, item.Bounds.Height / 2), popup)!.Value;
        await window.Clipboard!.SetTextAsync("before span copy");
        popup.MouseDown(itemPoint, MouseButton.Left);
        popup.MouseUp(itemPoint, MouseButton.Left);
        await UiTestHost.WaitForAsync(() => !menu.IsOpen);
        Assert.Equal("preview", await window.Clipboard!.TryGetTextAsync());

        async Task<TreeDataGridRow> WaitForRowAsync(IndexPath path)
        {
            TreeDataGridRow? result = null;
            await UiTestHost.WaitForAsync(() => source.TryGetModelAt(path, out var node) && !node.IsPlaceholder &&
                (result = grid.GetVisualDescendants().OfType<TreeDataGridRow>().FirstOrDefault(
                    item => item.IsEffectivelyVisible && ReferenceEquals(item.Model, node) && item.Bounds.Height > 0)) is not null);
            return result!;
        }

        TextBlock[] Headings(Control row) => row.GetVisualDescendants().OfType<TextBlock>()
            .Where(label => label.IsEffectivelyVisible && label.Name is "HierarchyFirstHeading" or "HierarchyMiddleHeading" or "HierarchyLastHeading")
            .OrderBy(label => InViewport(label).Left).ToArray();

        static TextBlock Text(Control row, string name) => Assert.Single(row.GetVisualDescendants().OfType<TextBlock>(),
            text => text.Name == name && text.IsEffectivelyVisible);

        void AssertKeyValueGeometry(TreeDataGridRow row)
        {
            var key = row.TryGetCell(0)!;
            var value = row.TryGetCell(1)!;
            var covered = row.TryGetCell(2)!;
            Assert.InRange(InViewport(key).Right - InViewport(value).Left, -1, 1);
            Assert.InRange(value.Bounds.Width, source.Columns[1].ActualWidth + source.Columns[2].ActualWidth - 1,
                source.Columns[1].ActualWidth + source.Columns[2].ActualWidth + 1);
            Assert.InRange(covered.Bounds.Width, 0, 0.1);
            Assert.False(covered.Focusable);
            Assert.False(covered.IsHitTestVisible);
            Assert.All(Headings(row), heading => Assert.False(Assert.Single(heading.TextLayout.TextLines).HasCollapsed));
        }

        Rect InViewport(Control control) => new(control.TranslatePoint(default, viewport)!.Value, control.Bounds.Size);

        void Expand(TreeDataGridRow row)
        {
            Click(Text(row, "HierarchyNameText"));
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        }

        void Click(Control control)
        {
            var point = ToWindow(control);
            window.MouseDown(point, MouseButton.Left);
            window.MouseUp(point, MouseButton.Left);
        }

        Point ToWindow(Control control) =>
            control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;
    }
}
