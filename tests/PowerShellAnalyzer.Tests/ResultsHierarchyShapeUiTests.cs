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
using ShapePath = Avalonia.Controls.Shapes.Path;

namespace PowerShellAnalyzer.Tests;

public sealed class ResultsHierarchyShapeUiTests
{
    [AvaloniaFact]
    public async Task CompactIndentKeepsDeepRowsDistinctWithoutTakingMoreLabelWidth()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        window.Width = 700;
        window.Height = 840;
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.ResultsExplorer;
        runspace.IsHierarchicalResultsMode = true;
        runspace.CommandText = """
            $d = [ordered]@{ Leaf = 'value' }
            foreach ($i in 1..16) { $d = [ordered]@{ Node = $d } }
            $d
            """;
        await shell.ViewModel.RunCommandCommand.ExecuteAsync(null);

        var grid = UiTestHost.FindRequiredDescendant<TreeDataGrid>(window, "HierarchicalResultsTreeGrid");
        var scroll = UiTestHost.FindRequiredDescendant<ScrollViewer>(grid, "PART_ScrollViewer");
        var viewport = UiTestHost.FindRequiredDescendant<ScrollContentPresenter>(scroll);
        var source = runspace.HierarchicalResultsTreeSource!;
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.HierarchicalResultRoots.Count == 1 &&
            window.ClientSize.Width == 700 && scroll.Viewport.Width is > 240 and < 281);

        var positions = new List<(double ChevronX, double LabelX, double LabelWidth, double ColumnWidth, string? DepthText)>();
        for (var depth = 0; depth <= 16; depth++)
        {
            var row = await RevealAsync(depth);
            var label = UiTestHost.FindRequiredDescendant<TextBlock>(row, "HierarchyNameText");
            var chevron = UiTestHost.FindRequiredDescendant<ShapePath>(row, "ChevronPath");
            await UiTestHost.WaitForAsync(() => InViewport(chevron) && InViewport(label));
            Assert.Equal(depth == 0 ? "0" : "Node", label.Text);
            Assert.False(Assert.Single(label.TextLayout.TextLines).HasCollapsed);
            var depthText = row.GetVisualDescendants().OfType<TextBlock>().SingleOrDefault(text =>
                text.Name == "HierarchyDepthText" && text.IsEffectivelyVisible)?.Text;
            positions.Add((chevron.TranslatePoint(default, row)!.Value.X, label.TranslatePoint(default, row)!.Value.X,
                label.Bounds.Width, row.TryGetCell(0)!.Bounds.Width, depthText));

            var point = chevron.TranslatePoint(new Rect(chevron.Bounds.Size).Center, window)!.Value;
            window.MouseDown(point, MouseButton.Left);
            window.MouseUp(point, MouseButton.Left);
            if (depth == 8)
            {
                await RevealAsync(depth + 1);
                await CaptureAsync("results-hierarchy-indent-700.png");
            }
        }

        var leaf = await RevealAsync(17);
        var leafLabel = UiTestHost.FindRequiredDescendant<TextBlock>(leaf, "HierarchyNameText");
        await UiTestHost.WaitForAsync(() => InViewport(leafLabel));
        Assert.Equal("Leaf", leafLabel.Text);
        Assert.False(Assert.Single(leafLabel.TextLayout.TextLines).HasCollapsed);
        await CaptureAsync("results-hierarchy-depth-labels-700.png");

        for (var depth = 1; depth <= 14; depth++)
        {
            var previous = positions[depth - 1];
            var current = positions[depth];
            var step = current.ChevronX - previous.ChevronX;
            Assert.True(step >= 1, $"Depth {depth - 1} -> {depth} chevron step was {step:F2} DIP.");
            Assert.Equal(step, current.LabelX - previous.LabelX, 1);
            if (depth <= 3)
            {
                Assert.Equal(7, step, 1);
            }
        }

        var root = positions[0];
        Assert.All(positions, position =>
        {
            // Overflow may add a vertical track during expansion. Compare within the actual column.
            Assert.True(position.LabelWidth - position.ColumnWidth >= root.LabelWidth - root.ColumnWidth - 35);
            Assert.Equal(root.LabelX + root.LabelWidth - root.ColumnWidth,
                position.LabelX + position.LabelWidth - position.ColumnWidth, 1);
        });
        Assert.Equal("14", positions[14].DepthText);
        Assert.Equal("15", positions[15].DepthText);
        Assert.Equal("16", positions[16].DepthText);
        Assert.Equal("17", UiTestHost.FindRequiredDescendant<TextBlock>(leaf, "HierarchyDepthText").Text);

        async Task<TreeDataGridRow> RevealAsync(int depth)
        {
            var path = new IndexPath(new int[depth + 1]);
            await UiTestHost.WaitForAsync(() => source.TryGetModelAt(path, out var node) && !node.IsPlaceholder &&
                source.Rows.ModelIndexToRowIndex(path) >= 0);
            var index = source.Rows.ModelIndexToRowIndex(path);
            grid.RowsPresenter!.BringIntoView(index);
            await UiTestHost.WaitForAsync(() => grid.TryGetRow(index) is { Bounds.Height: > 0 } row &&
                source.TryGetModelAt(path, out var node) && ReferenceEquals(row.Model, node));
            return grid.TryGetRow(index)!;
        }

        bool InViewport(Control control) => control.IsEffectivelyVisible && control.Bounds.Width > 0 &&
            control.Bounds.Height > 0 && control.TranslatePoint(default, viewport) is { } origin &&
            new Rect(viewport.Bounds.Size).Inflate(1).Contains(new Rect(origin, control.Bounds.Size));

        async Task CaptureAsync(string name) => Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, name,
            Environment.GetEnvironmentVariable("PSA_HIERARCHY_INDENT_ARTIFACT_ROOT") ?? shell.ContentRoot)));
    }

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
