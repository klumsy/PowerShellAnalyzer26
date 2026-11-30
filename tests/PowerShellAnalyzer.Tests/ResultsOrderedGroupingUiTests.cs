using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Input.Raw;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.Tests;

public sealed class ResultsOrderedGroupingUiTests
{
    private const string Fixture = """
        [pscustomobject]@{Team='A'; State='Ready'; Score=20}
        [pscustomobject]@{Team='A'; State='Ready'; Score=3}
        [pscustomobject]@{Team='A'; State='Hold';  Score=9}
        [pscustomobject]@{Team='B'; State='Ready'; Score=2}
        """;

    [AvaloniaFact]
    public async Task TeamThenStateUsesTwoBranchesAndPreservesTypedLeafIdentity()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        window.Width = window.MinWidth;
        window.Height = window.MinHeight;
        var vm = shell.ViewModel;
        var runspace = vm.SelectedRunspace!;
        var view = window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!;
        var grid = view.FindControl<TreeDataGrid>("ResultsTreeGrid")!;
        var group = view.FindControl<ComboBox>("ResultGroupingComboBox")!;
        var sort = view.FindControl<ComboBox>("ResultSortComboBox")!;
        var toolbar = view.FindControl<Grid>("ResultsExplorerToolbar")!;
        await RunAsync(runspace, Fixture, 4);
        Assert.True(group.Focus());
        Press(Key.Down, PhysicalKey.ArrowDown);
        Assert.Equal("Team", runspace.SelectedResultGrouping);
        Assert.True(sort.Focus());
        for (var i = 0; i < 3; i++)
        {
            Press(Key.Down, PhysicalKey.ArrowDown);
        }
        Assert.Equal("Score", runspace.SelectedResultSortColumn);
        var keys = Assert.IsType<Button>(view.FindControl<Button>("ResultGroupKeysButton"));
        Assert.Equal(new Size(700, 560), window.ClientSize);
        Assert.True(Bounds(toolbar).Inflate(1).Contains(Bounds(keys)));
        Assert.InRange(Bounds(keys).Center.Y - Bounds(group).Center.Y, -2, 2);
        Assert.True(keys.Focus());
        Press(Key.Space, PhysicalKey.Space);
        var content = Assert.IsType<StackPanel>(Assert.IsType<Flyout>(keys.Flyout).Content);
        var keyList = UiTestHost.FindRequiredDescendant<ListBox>(content, "ResultGroupKeyList");
        var thenBy = UiTestHost.FindRequiredDescendant<ComboBox>(content, "ResultThenGroupByComboBox");
        var add = UiTestHost.FindRequiredDescendant<Button>(content, "ResultGroupKeyAdd");
        await UiTestHost.WaitForAsync(() => keyList.IsKeyboardFocusWithin);
        TabTo(thenBy);
        for (var i = 0; i < thenBy.Items.Count && !Equals(thenBy.SelectedItem, "State"); i++)
        {
            Press(Key.Down, PhysicalKey.ArrowDown);
        }
        Assert.Equal("State", thenBy.SelectedItem);
        Assert.Equal("1. Team", Assert.Single(keyList.Items));
        Press(Key.Tab, PhysicalKey.Tab);
        Assert.True(add.IsFocused);
        Press(Key.Space, PhysicalKey.Space);
        Assert.Equal(new[] {"1. Team", "2. State"}, keyList.Items.Cast<string>());
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "results-ordered-grouping-keys-700.png", shell.ContentRoot)));
        Press(Key.Escape, PhysicalKey.Escape);
        await UiTestHost.WaitForAsync(() => !keys.Flyout!.IsOpen);

        var source = runspace.GroupedResultsTreeSource!;
        var roots = source.Items.ToArray();
        Assert.Equal(new[] {"A", "B"}, roots.Select(node => node.GroupKey));
        Assert.Equal(new[] {"Hold", "Ready"}, roots[0].Children.Select(node => node.GroupKey));
        Assert.Equal("Ready", Assert.Single(roots[1].Children).GroupKey);
        Assert.Equal(new[] {"3", "20"}, roots[0].Children[1].Children.Select(node => node.Row!["Score"]));
        var top = await RowAsync(roots[0]);
        Assert.Equal("3", Assert.Single(VisibleCounts(top)).Text);
        Click(top.TryGetCell(0)!);
        Press(Key.Right, PhysicalKey.ArrowRight);
        Press(Key.Right, PhysicalKey.ArrowRight);
        Assert.Same(roots[0].Children[0], source.RowSelection!.SelectedItem);
        Assert.True((await RowAsync(roots[0].Children[0])).IsKeyboardFocusWithin);
        Press(Key.Down, PhysicalKey.ArrowDown);
        var ready = roots[0].Children[1];
        Assert.Same(ready, source.RowSelection.SelectedItem);
        var readyRow = await RowAsync(ready);
        var readyBadge = Assert.Single(VisibleCounts(readyRow));
        Assert.Equal("2", readyBadge.Text);
        Assert.True(Bounds(readyRow.TryGetCell(0)!).Inflate(1).Contains(Bounds(readyBadge)));
        Assert.Contains("2 of 4", runspace.ResultSummaryText);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "results-ordered-grouping-700.png", shell.ContentRoot)));
        Press(Key.C, PhysicalKey.C, RawInputModifiers.Control);
        Assert.Equal(ready.Label, await window.Clipboard!.TryGetTextAsync());
        Press(Key.Right, PhysicalKey.ArrowRight);
        Press(Key.Right, PhysicalKey.ArrowRight);
        var leaf = ready.Children[0];
        await UiTestHost.WaitForAsync(() => ReferenceEquals(leaf.Row, runspace.SelectedResultRow) &&
            ReferenceEquals(leaf.Row!.Source, runspace.CurrentInspectorRawValue));
        var leafRow = await RowAsync(leaf);
        Assert.True(leafRow.IsKeyboardFocusWithin);
        Assert.Empty(VisibleCounts(leafRow));
        var viewer = UiTestHost.FindRequiredDescendant<ScrollViewer>(grid, "PART_ScrollViewer");
        var viewport = UiTestHost.FindRequiredDescendant<ScrollContentPresenter>(viewer, "PART_ContentPresenter");
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
        var body = Bounds(viewport);
        var leafBounds = Bounds(leafRow.TryGetCell(0)!);
        Assert.True(body.Inflate(1).Contains(leafBounds), $"Focused leaf {leafBounds}; viewport {body}; offset {viewer.Offset}.");
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "results-ordered-grouping-selected-700.png", shell.ContentRoot)));
        var target = runspace.SelectedInspectorTarget;
        Press(Key.C, PhysicalKey.C, RawInputModifiers.Control);
        Assert.Equal("PSCustomObject\tA\tReady\t3", await window.Clipboard!.TryGetTextAsync());
        Press(Key.Enter, PhysicalKey.Enter);
        await UiTestHost.WaitForAsync(() => runspace.IsHierarchicalResultsMode &&
            ReferenceEquals(leaf.Row!.Source, runspace.SelectedHierarchicalResultNode?.RawValue));
        Click(view.FindControl<ToggleButton>("ResultHierarchicalToggle")!);
        await UiTestHost.WaitForAsync(() => grid.IsEffectivelyVisible && ReferenceEquals(leaf.Row, runspace.SelectedResultRow));
        Assert.Same(target, runspace.SelectedInspectorTarget);

        Click(keys);
        await UiTestHost.WaitForAsync(() => keyList.IsKeyboardFocusWithin);
        Press(Key.Down, PhysicalKey.ArrowDown);
        var up = UiTestHost.FindRequiredDescendant<Button>(content, "ResultGroupKeyUp");
        TabTo(up);
        Press(Key.Space, PhysicalKey.Space);
        Assert.Equal("State", runspace.SelectedResultGrouping);
        Assert.Same(leaf.Row, runspace.SelectedResultRow);
        Assert.Same(target, runspace.SelectedInspectorTarget);
        Press(Key.Escape, PhysicalKey.Escape);
        await UiTestHost.WaitForAsync(() => !keys.Flyout!.IsOpen);

        await RunAsync(runspace, Fixture, 4);
        Assert.Equal("State", runspace.SelectedResultGrouping);
        Assert.Null(runspace.SelectedResultRow);
        Assert.Equal(new[] {"A", "B"}, runspace.GroupedResultsTreeSource!.Items.Single(node => node.GroupKey == "Ready")
            .Children.Select(node => node.GroupKey));

        await RunAsync(runspace, "[pscustomobject]@{Team='A'; Score=7}", 1);
        Assert.Equal("Team", runspace.SelectedResultGrouping);
        Assert.Equal(new[] { "State", "Team" }, runspace.AuthoredResultGroupKeys);
        await RunAsync(runspace, Fixture, 4);
        Assert.Equal("State", runspace.SelectedResultGrouping);
        Assert.Equal(new[] { "State", "Team" }, runspace.ActiveResultGroupKeys);

        // Leave a draft choice uncommitted, then move to a different runspace.
        Click(keys);
        await UiTestHost.WaitForAsync(() => keyList.IsKeyboardFocusWithin);
        TabTo(thenBy);
        Press(Key.Down, PhysicalKey.ArrowDown);
        Assert.IsType<string>(thenBy.SelectedItem);
        await vm.NewRunspaceCommand.ExecuteAsync(null);
        var other = vm.SelectedRunspace!;
        await RunAsync(other, Fixture, 4);
        Assert.False(keys.Flyout!.IsOpen);
        Assert.Equal(RunspaceTabViewModel.TypeResultGrouping, Assert.Single(other.AuthoredResultGroupKeys));
        Click(keys);
        await UiTestHost.WaitForAsync(() => keyList.IsKeyboardFocusWithin);
        Assert.Null(thenBy.SelectedItem);
        Press(Key.Escape, PhysicalKey.Escape);
        vm.SelectedRunspace = runspace;
        Assert.Equal(new[] { "State", "Team" }, runspace.ActiveResultGroupKeys);

        async Task RunAsync(RunspaceTabViewModel owner, string script, int count)
        {
            owner.SelectedWorkspaceTab = RunspaceWorkspaceTab.ResultsExplorer;
            owner.CommandText = script;
            await vm.RunCommandCommand.ExecuteAsync(null);
            await UiTestHost.WaitForAsync(() => !owner.IsBusy && owner.VisibleResultRows.Count == count && grid.IsEffectivelyVisible);
        }

        async Task<TreeDataGridRow> RowAsync(ResultTreeNodeViewModel node)
        {
            TreeDataGridRow? row = null;
            await UiTestHost.WaitForAsync(() => (row = grid.GetVisualDescendants().OfType<TreeDataGridRow>()
                .FirstOrDefault(row => row.IsEffectivelyVisible && ReferenceEquals(row.Model, node))) is not null);
            return row!;
        }

        static IEnumerable<TextBlock> VisibleCounts(TreeDataGridRow row) => row.GetVisualDescendants().OfType<TextBlock>()
            .Where(block => block is { Name: "ResultGroupCountText", IsEffectivelyVisible: true });

        void TabTo(Control target)
        {
            for (var i = 0; !target.IsFocused && i < 10; i++)
            {
                Press(Key.Tab, PhysicalKey.Tab);
            }
            Assert.True(target.IsFocused);
        }

        Rect Bounds(Control control) => new(control.TranslatePoint(default, window)!.Value, control.Bounds.Size);
        void Click(Control control)
        {
            var point = Bounds(control).Center;
            window.MouseDown(point, MouseButton.Left);
            window.MouseUp(point, MouseButton.Left);
        }
        void Press(Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None)
        {
            window.KeyPress(key, modifiers, physical, null);
            window.KeyRelease(key, modifiers, physical, null);
        }
    }

    [AvaloniaFact]
    public async Task MissingValuesAreOneBucketNotTheLiteralCaptionAndFourLevelsStayOrdered()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var runspace = shell.ViewModel.SelectedRunspace!;
        runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.ResultsExplorer;
        runspace.CommandText = """
            [pscustomobject]@{Team='A'; State=$null; Kind='Desk'; Seat=20; Floor=1}
            [pscustomobject]@{Team='A';              Kind='Desk'; Seat=3; Floor=1}
            [pscustomobject]@{Team='A'; State=' ';   Kind='Desk'; Seat=2; Floor=1}
            [pscustomobject]@{Team='A'; State='(blank)'; Kind='Desk'; Seat=1; Floor=1}
            """;
        await shell.ViewModel.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.VisibleResultRows.Count == 4);
        runspace.SetResultSort([new("Team"), new("Seat")]);
        runspace.SetResultGroupingKeys(["Team", "State", "Kind", "Seat", "Floor"]);
        Assert.Equal(new[] { "Team", "State", "Kind", "Seat" }, runspace.ActiveResultGroupKeys);
        var root = Assert.Single(runspace.GroupedResultsTreeSource!.Items);
        Assert.Equal(new[] { "\"(blank)\"", "(blank)" }, root.Children.Select(node => node.GroupKey));
        var blank = root.Children[1];
        Assert.Equal(3, blank.Group!.Count);
        var desk = Assert.Single(blank.Children);
        Assert.Equal(new[] { "2", "3", "20" }, desk.Children.Select(node => node.GroupKey));
        Assert.Equal(new[] {2, 1, 0}, desk.Children.Select(node => Assert.Single(node.Children).Row!.OutputIndex));
        Assert.Equal(3, Assert.Single(Assert.Single(Assert.Single(root.Children[0].Children).Children).Children).Row!.OutputIndex);
        runspace.SelectedResultGrouping = RunspaceTabViewModel.NoResultGrouping;
        Assert.Empty(runspace.AuthoredResultGroupKeys);
        Assert.All(runspace.GroupedResultsTreeSource!.Items, node => Assert.False(node.IsGroup));
    }
}
