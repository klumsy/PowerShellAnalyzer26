using System.Collections.Specialized;
using System.Management.Automation;
using System.Text.RegularExpressions;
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

public sealed class InspectorCollectionPagingUiTests
{
    [AvaloniaTheory]
    [InlineData(220)]
    [InlineData(280)]
    public async Task DetailsTreePagesDictionaryWithoutRetargetingCopyPath(int paneWidth)
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        window.Width = 1040;
        window.Height = 840;
        window.SetInspectorPaneWidth(paneWidth);
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.ResultsExplorer;
        runspace.IsHierarchicalResultsMode = true;

        var demo = File.ReadAllText(Path.Combine(shell.ContentRoot, "scripts", "80-Results-Grouping-And-Hierarchy-Demo.ps1"));
        var region = Regex.Match(demo, @"(?ms)^#region @5[^\r\n]*\r?\n(.*?)^#endregion\b");
        Assert.True(region.Success, "The results demo must contain the @5 dictionary fixture.");
        runspace.CommandText = region.Groups[1].Value;
        await shell.ViewModel.RunCommandCommand.ExecuteAsync(null);

        var grid = UiTestHost.FindRequiredDescendant<TreeDataGrid>(window, "HierarchicalResultsTreeGrid");
        var source = runspace.HierarchicalResultsTreeSource!;
        var resultIndex = new IndexPath(0);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && source.TryGetModelAt(resultIndex, out _));
        var result = Assert.Single(runspace.HierarchicalResultRoots);
        var dictionary = Assert.IsType<OrderedDictionary>(PSObject.AsPSObject(result.RawValue!).BaseObject);
        var keys = Enumerable.Range(1, 58).Select(index => $"node-{index:D2}").ToArray();
        Assert.Equal(keys, dictionary.Keys.Cast<string>());

        grid.RowsPresenter!.BringIntoView(source.Rows.ModelIndexToRowIndex(resultIndex));
        Control? resultCell = null;
        await UiTestHost.WaitForAsync(() => (resultCell = grid.GetVisualDescendants().OfType<TreeDataGridRow>()
            .FirstOrDefault(row => row.IsEffectivelyVisible && ReferenceEquals(row.Model, result))?.TryGetCell(0)) is
            { Bounds.Width: > 0, Bounds.Height: > 0 });
        Click(resultCell!);
        await UiTestHost.WaitForAsync(() => ReferenceEquals(runspace.CurrentInspectorRawValue, result.RawValue) &&
            runspace.PropertyTree.Count == 1);

        var pane = window.FindControl<Border>("InspectorPane")!;
        var inspector = UiTestHost.FindRequiredDescendant<InspectorToolView>(pane);
        var details = inspector.FindControl<ToggleButton>("InspectorDetailsToggle")!;
        var tabs = inspector.FindControl<TabControl>("InspectorDetailsTabs")!;
        var tree = inspector.FindControl<TreeView>("InspectorDetailsTree")!;
        var filter = inspector.FindControl<TextBox>("InspectorPropertyFilter")!;
        var noMatches = inspector.FindControl<TextBlock>("InspectorTreeNoMatches")!;
        var selectedPath = inspector.FindControl<TextBlock>("InspectorSelectedPath")!;
        var copyPath = inspector.FindControl<Button>("InspectorCopyPathButton")!;
        var clipboard = window.Clipboard!;

        await UiTestHost.WaitForAsync(() => details.IsEffectivelyVisible && details.Bounds.Width > 0);
        if (details.IsChecked != true)
        {
            Click(details);
        }
        await UiTestHost.WaitForAsync(() => tree.IsEffectivelyVisible && tree.Bounds.Height > 0);
        Assert.Equal("Tree", Assert.IsType<TabItem>(tabs.SelectedItem).Header);
        Assert.Equal(paneWidth, pane.Bounds.Width);
        AssertFits(tree, pane);
        AssertFits(filter, pane);
        AssertFits(copyPath, pane);

        var viewport = UiTestHost.FindRequiredDescendant<ScrollContentPresenter>(tree, "PART_ContentPresenter");
        var rootHeader = await ShowHeaderAsync("$");
        Click(rootHeader);
        if (Row("$")?.IsExpanded == false)
        {
            Press(Key.Right, PhysicalKey.ArrowRight);
        }
        await UiTestHost.WaitForAsync(() => Row("$") is { IsExpanded: true });
        Assert.Equal(keys.Take(20).Select(KeyPath), LoadedPaths());
        Assert.Null(Row(KeyPath("node-21")));
        Assert.Null(Row(KeyPath("node-58")));

        const string previousPath = "$['node-20']";
        const string nextPath = "$['node-21']";
        const string lastPath = "$['node-58']";
        Click(await ShowHeaderAsync(previousPath));
        await UiTestHost.WaitForAsync(() => selectedPath.Text == previousPath);
        await AssertCopiedPathAsync(previousPath);
        await CaptureAsync("node-20");

        var changedPaths = new List<string?>();
        runspace.PropertyChanged += RecordPathChange;
        try
        {
            var button = await ShowPageButtonAsync();
            await CaptureAsync("load-more");
            Click(button);
            await UiTestHost.WaitForAsync(() => Row(nextPath) is { Bounds.Height: > 0 });
            var firstAppend = LoadedPaths();
            Assert.InRange(firstAppend.Length, 21, 57);
            Assert.Equal(keys.Take(firstAppend.Length).Select(KeyPath), firstAppend);
            await AssertCopiedPathAsync(previousPath);

            button = await ShowPageButtonAsync();
            Assert.True(button.Focus(NavigationMethod.Tab));
            Assert.True(button.IsFocused);
            Assert.Equal(previousPath, selectedPath.Text);
            Assert.True(copyPath.IsEffectivelyEnabled);
            Press(Key.Space, PhysicalKey.Space);
            await UiTestHost.WaitForAsync(() => Row(lastPath) is { Bounds.Height: > 0 } && !PageButtons().Any());
            Assert.Equal(keys.Select(KeyPath), LoadedPaths());
            await AssertCopiedPathAsync(previousPath);
            Assert.All(changedPaths, path => Assert.Equal(previousPath, path));
        }
        finally
        {
            runspace.PropertyChanged -= RecordPathChange;
        }

        Click(await ShowHeaderAsync(nextPath));
        await UiTestHost.WaitForAsync(() => selectedPath.Text == nextPath);
        await AssertCopiedPathAsync(nextPath);

        Click(filter);
        Assert.True(filter.IsFocused);
        window.KeyTextInput("node-58");
        await UiTestHost.WaitForAsync(() => filter.Text == "node-58" && Row(lastPath) is { Bounds.Height: > 0 } &&
            Row(nextPath) is null);
        Assert.False(noMatches.IsEffectivelyVisible);
        Assert.Equal(new[] { lastPath }, LoadedPaths());
        AssertFits(filter, pane);
        AssertFits(await ShowHeaderAsync(lastPath), viewport);
        await CaptureAsync("filtered-node-58");

        Press(Key.Escape, PhysicalKey.Escape);
        await UiTestHost.WaitForAsync(() => string.IsNullOrEmpty(filter.Text) && Row(lastPath) is { Bounds.Height: > 0 });
        Assert.Equal(keys.Select(KeyPath), LoadedPaths());
        Assert.Empty(PageButtons());

        static string KeyPath(string key) => $"$['{key}']";

        string?[] LoadedPaths() => Assert.Single(runspace.PropertyTree).Children
            .Select(node => node.CapturedPath).Where(path => path is not null).ToArray();

        TreeViewItem? Row(string expectedPath) => tree.GetVisualDescendants().OfType<TreeViewItem>()
            .SingleOrDefault(row => row.IsEffectivelyVisible && row.DataContext is PropertyNodeViewModel node &&
                node.CapturedPath == expectedPath);

        IEnumerable<Button> PageButtons() => tree.GetVisualDescendants().OfType<Button>()
            .Where(button => button.Name == "InspectorCollectionPageButton" && button.IsEffectivelyVisible);

        async Task<Control> ShowHeaderAsync(string expectedPath)
        {
            await UiTestHost.WaitForAsync(() => Row(expectedPath) is { Bounds.Height: > 0 });
            var row = Row(expectedPath)!;
            var header = Assert.Single(row.GetVisualDescendants().OfType<Control>(), control =>
                control.Name == "PART_Header" && ReferenceEquals(control.TemplatedParent, row));
            await BringIntoViewportAsync(header);
            return header;
        }

        async Task<Button> ShowPageButtonAsync()
        {
            var button = Assert.Single(PageButtons());
            Assert.True(button.IsEffectivelyEnabled);
            await BringIntoViewportAsync(button);
            AssertFits(button, viewport);
            AssertFits(button, pane);
            return button;
        }

        async Task BringIntoViewportAsync(Control control)
        {
            control.BringIntoView();
            await UiTestHost.WaitForAsync(() => control.Bounds.Height > 0 && control.Bounds.Width > 0 &&
                control.TranslatePoint(new Rect(control.Bounds.Size).Center, viewport) is { } center &&
                new Rect(viewport.Bounds.Size).Contains(center));
        }

        async Task AssertCopiedPathAsync(string expected)
        {
            Assert.Equal(expected, Assert.IsType<PropertyNodeViewModel>(tree.SelectedItem).CapturedPath);
            Assert.Equal(expected, selectedPath.Text);
            Assert.True(copyPath.IsEffectivelyEnabled);
            await clipboard.SetTextAsync("clipboard sentinel");
            Click(copyPath);
            Assert.Equal(expected, await clipboard.TryGetTextAsync());
        }

        void RecordPathChange(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(RunspaceTabViewModel.SelectedPropertyPath))
            {
                changedPaths.Add(runspace.SelectedPropertyPath);
            }
        }

        async Task CaptureAsync(string state) => Assert.True(File.Exists(await UiTestHost.CaptureAsync(window,
            $"inspector-collection-paging-{state}-{paneWidth}.png", shell.ContentRoot)));

        void Click(Control control)
        {
            var point = control.TranslatePoint(new Rect(control.Bounds.Size).Center, window)!.Value;
            window.MouseDown(point, MouseButton.Left);
            window.MouseUp(point, MouseButton.Left);
        }

        void Press(Key key, PhysicalKey physicalKey)
        {
            window.KeyPress(key, RawInputModifiers.None, physicalKey, null);
            window.KeyRelease(key, RawInputModifiers.None, physicalKey, null);
        }
    }

    private static void AssertFits(Control control, Control host)
    {
        Assert.True(control.Bounds.Width > 0 && control.Bounds.Height > 0);
        var bounds = new Rect(control.TranslatePoint(default, host)!.Value, control.Bounds.Size);
        Assert.True(new Rect(host.Bounds.Size).Inflate(1).Contains(bounds),
            $"{control.Name} bounds {bounds} must fit inside {host.Name} ({host.Bounds.Size}).");
    }
}
