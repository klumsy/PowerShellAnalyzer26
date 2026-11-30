using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.Tests;

public sealed class ResultsHierarchyPagingUiTests
{
    [AvaloniaFact]
    public async Task RightRightEnterSelectsAndExpandsTheExactNestedDictionaryRow()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.ResultsExplorer;
        runspace.CommandText = "[ordered]@{ Nested = [ordered]@{ Leaf = 42 } }";
        await shell.ViewModel.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.ResultRows.Count == 1);

        var mode = UiTestHost.FindRequiredDescendant<ToggleButton>(window, "ResultHierarchicalToggle");
        Assert.True(mode.Focus());
        Press(Key.Space, PhysicalKey.Space, " ");

        var grid = UiTestHost.FindRequiredDescendant<TreeDataGrid>(window, "HierarchicalResultsTreeGrid");
        var source = runspace.HierarchicalResultsTreeSource!;
        var selection = source.RowSelection!;
        var rootPath = new IndexPath(0);
        var nestedPath = new IndexPath(0, 0);
        var leafPath = new IndexPath(0, 0, 0);

        await UiTestHost.WaitForAsync(() => runspace.IsHierarchicalResultsMode &&
            VisibleRow(rootPath)?.TryGetCell(0) is { IsEffectivelyVisible: true });
        var rootRow = VisibleRow(rootPath)!;
        Assert.Single(source.Rows);
        selection.SelectedIndex = rootPath;
        Assert.True(rootRow.TryGetCell(0)!.Focus(NavigationMethod.Directional));
        Press(Key.Right, PhysicalKey.ArrowRight);

        await UiTestHost.WaitForAsync(() => VisibleRow(nestedPath)?.Model is HierarchicalResultNodeViewModel { Name: "Nested" });
        var nestedRow = VisibleRow(nestedPath)!;
        Assert.Equal(rootPath, selection.SelectedIndex);
        Assert.True(rootRow.IsKeyboardFocusWithin);
        Assert.Null(VisibleRow(leafPath));

        Press(Key.Right, PhysicalKey.ArrowRight);
        Assert.Equal(nestedPath, selection.SelectedIndex);
        Assert.Same(nestedRow.Model, selection.SelectedItem);
        Assert.True(nestedRow.IsSelected);
        Assert.True(nestedRow.IsKeyboardFocusWithin);

        Press(Key.Enter, PhysicalKey.Enter);
        await UiTestHost.WaitForAsync(() => VisibleRow(leafPath)?.Model is HierarchicalResultNodeViewModel { Name: "Leaf", Contents: "42" });
        Assert.Same(nestedRow.Model, VisibleRow(nestedPath)?.Model);
        Assert.Equal(nestedPath, selection.SelectedIndex);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "results-hierarchy-keyboard-nested.png", shell.ContentRoot)));

        TreeDataGridRow? VisibleRow(IndexPath path)
        {
            var index = source.Rows.ModelIndexToRowIndex(path);
            return index >= 0 && grid.TryGetRow(index) is { IsEffectivelyVisible: true, Bounds.Height: > 0 } row &&
                source.TryGetModelAt(path, out var model) && ReferenceEquals(row.Model, model) ? row : null;
        }

        void Press(Key key, PhysicalKey physicalKey, string? text = null)
        {
            window.KeyPress(key, RawInputModifiers.None, physicalKey, text);
            window.KeyRelease(key, RawInputModifiers.None, physicalKey, text);
        }
    }

    [AvaloniaFact]
    public async Task KeyboardAndPointerAppendDictionaryPagesAtTheirOriginalDepth()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        window.Width = window.MinWidth;
        window.Height = 840;
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.ResultsExplorer;
        runspace.IsHierarchicalResultsMode = true;
        runspace.CommandText = "& { $sample = [ordered]@{}; 0..57 | ForEach-Object { $sample[('key-{0:D2}' -f $_)] = $_ }; $sample }";
        await shell.ViewModel.RunCommandCommand.ExecuteAsync(null);
        var grid = UiTestHost.FindRequiredDescendant<TreeDataGrid>(window, "HierarchicalResultsTreeGrid");
        var source = runspace.HierarchicalResultsTreeSource!;
        var rootPath = new IndexPath(0);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && source.TryGetModelAt(rootPath, out _));
        var root = Assert.Single(runspace.HierarchicalResultRoots);
        var rootRow = await ShowRowAsync(rootPath);
        Click(rootRow.TryGetCell(0)!);
        PressEnter();
        await UiTestHost.WaitForAsync(() => root.Children is { Count: 25 } children && children[^1].IsContinuation);
        var prefix = root.Children.Take(24).ToArray();
        var firstMore = new IndexPath(0, 24);
        var next = await ShowRowAsync(firstMore);
        var load = Assert.Single(next.GetVisualDescendants().OfType<Button>(), button =>
            button.Name == "HierarchyLoadMoreButton" && button.IsEffectivelyVisible);
        Assert.Equal("Load more", load.Content);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "results-hierarchy-load-more-280.png", shell.ContentRoot)));

        Click(next.TryGetCell(0)!);
        Assert.True(ReferenceEquals(source.RowSelection!.SelectedItem, root.Children[24]));
        var clipboard = window.Clipboard!;
        await clipboard.SetTextAsync("unchanged");
        window.KeyPress(Key.C, RawInputModifiers.Control, PhysicalKey.C, null);
        Assert.Equal("unchanged", await clipboard.TryGetTextAsync());
        window.KeyPress(Key.C, RawInputModifiers.Control | RawInputModifiers.Shift, PhysicalKey.C, null);
        Assert.Equal("unchanged", await clipboard.TryGetTextAsync());
        PressEnter();
        await UiTestHost.WaitForAsync(() => root.Children.Count == 49 && root.Children[24].Name == "key-24" &&
            ReferenceEquals(source.RowSelection.SelectedItem, root.Children[24]) && source.RowSelection.SelectedIndex == firstMore);
        Assert.Equal(prefix, root.Children.Take(24));
        Assert.Same(root.Children[24].RawValue, runspace.CurrentInspectorRawValue);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "results-hierarchy-page-appended-280.png", shell.ContentRoot)));

        var oldSelection = source.RowSelection.SelectedItem;
        var lastMore = new IndexPath(0, 48);
        var lastAction = await ShowRowAsync(lastMore);
        Click(Assert.Single(lastAction.GetVisualDescendants().OfType<Button>(), button =>
            button.Name == "HierarchyLoadMoreButton" && button.IsEffectivelyVisible));
        await UiTestHost.WaitForAsync(() => root.Children.Count == 58 && root.Children[48].Name == "key-48");
        Assert.Same(oldSelection, source.RowSelection.SelectedItem);
        Assert.All(root.Children, node => Assert.False(node.IsContinuation));
        Assert.Equal(Enumerable.Range(0, 58).Select(index => $"key-{index:D2}"), root.Children.Select(node => node.Name));

        var key = await ShowRowAsync(lastMore);
        Click(key.TryGetCell(1)!);
        window.KeyPress(Key.C, RawInputModifiers.Control, PhysicalKey.C, null);
        Assert.Equal("key-48\t48", await clipboard.TryGetTextAsync());

        async Task<TreeDataGridRow> ShowRowAsync(IndexPath path)
        {
            var index = source.Rows.ModelIndexToRowIndex(path);
            Assert.True(index >= 0);
            grid.RowsPresenter!.BringIntoView(index);
            TreeDataGridRow? result = null;
            await UiTestHost.WaitForAsync(() => source.TryGetModelAt(path, out var model) &&
                (result = grid.GetVisualDescendants().OfType<TreeDataGridRow>().FirstOrDefault(row =>
                    row.IsEffectivelyVisible && row.Bounds.Height > 0 && ReferenceEquals(row.Model, model))) is not null);
            return result!;
        }

        void Click(Control target)
        {
            var point = target.TranslatePoint(new Point(target.Bounds.Width / 2, target.Bounds.Height / 2), window)!.Value;
            window.MouseDown(point, MouseButton.Left);
            window.MouseUp(point, MouseButton.Left);
        }

        void PressEnter()
        {
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        }
    }

    [AvaloniaFact]
    public async Task APageLoadingDuringRerunCannotPublishIntoTheNewResults()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.ResultsExplorer;
        runspace.IsHierarchicalResultsMode = true;
        var source = runspace.HierarchicalResultsTreeSource!;
        var workerStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        var pending = HierarchicalResultNodeViewModel.Continuation(ResultHierarchyRowShape.Sequence, lifetime =>
        {
            workerStarted.TrySetResult();
            release.Wait(lifetime);
            return [new("1", "String", "old value", "old value")];
        });
        var root = new HierarchicalResultNodeViewModel("0", "List", "[2 items]", loadChildren: _ =>
            [new("0", "String", "first value", "first value"), pending]);
        runspace.HierarchicalResultRoots.Add(root);
        source.Expand(new IndexPath(0));
        await UiTestHost.WaitForAsync(() => root.Children.LastOrDefault() == pending);
        var load = shell.ViewModel.LoadNextHierarchyPageAsync(runspace, new IndexPath(0, 1), pending);
        try
        {
            await workerStarted.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            Assert.True(pending.IsLoadingPage);
            Assert.Null(await shell.ViewModel.LoadNextHierarchyPageAsync(runspace, new IndexPath(0, 1), pending));
            runspace.CommandText = "'new value'";
            await shell.ViewModel.RunCommandCommand.ExecuteAsync(null);
            await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.HierarchicalResultRoots.Count == 1 &&
                runspace.HierarchicalResultRoots[0].Contents == "new value");
            Assert.Null(await load);
            Assert.Same(pending, root.Children[1]);
            Assert.Empty(runspace.HierarchicalResultRoots[0].Children);
        }
        finally
        {
            release.Set();
            await load;
        }
    }
}
