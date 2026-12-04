using System.Collections;
using System.ComponentModel;
using System.Management.Automation;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Models.TreeDataGrid;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Tests;

public sealed class ResultsExplorerMultiSortUiTests
{
    private const string Fixture = """
        [pscustomobject]@{ Team = 'A'; Score = 20; When = [datetime]'2025-01-10' }
        [pscustomobject]@{ Team = 'B'; Score = 2;  When = [datetime]'2025-01-02' }
        [pscustomobject]@{ Team = 'A'; Score = 3;  When = [datetime]'2025-01-02' }
        [pscustomobject]@{ Team = 'B'; Score = 10; When = [datetime]'2025-01-10' }
        """;

    [AvaloniaFact]
    public async Task KeyboardSortKeepsOccurrenceWithinAHistoryAndOnlyPreferencesThroughRerun()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var ui = new Surface(shell);
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        await ui.RunAsync(runspace);
        ui.ShowTeamAndScore(runspace);
        var sort = ui.Control<ComboBox>("ResultSortComboBox");
        var direction = ui.Control<ToggleButton>("ResultSortDirectionToggle");
        var sortKeys = ui.Control<Button>("ResultSortKeysButton");
        var toolbar = ui.Control<Grid>("ResultsExplorerToolbar");
        await UiTestHost.WaitForAsync(() => Equals(sort.SelectedItem, "Type"));
        Assert.True(sort.Focus());
        Press(sort, Key.Down, PhysicalKey.ArrowDown);
        await ui.WaitForRows(0, 2, 1, 3);
        Click(ui.Row(2));
        await UiTestHost.WaitForAsync(() => ui.Row(2)?.IsSelected == true && ReferenceEquals(runspace.CurrentInspectorRawValue, runspace.ResultRows[2]));
        var selected = runspace.SelectedResultRow;
        var inspector = runspace.SelectedInspectorTarget;

        Assert.True(direction.Focus());
        Press(direction, Key.Tab, PhysicalKey.Tab);
        Assert.True(sortKeys.IsFocused);
        Press(sortKeys, Key.Space, PhysicalKey.Space);
        var content = Assert.IsType<StackPanel>(Assert.IsType<Flyout>(sortKeys.Flyout).Content);
        var list = Find<ListBox>(content, "ResultSortKeyList");
        var thenBy = Find<ComboBox>(content, "ResultThenByComboBox");
        var add = Find<Button>(content, "ResultSortKeyAdd");
        var flip = Find<Button>(content, "ResultSortKeyDirection");
        var earlier = Find<Button>(content, "ResultSortKeyUp");
        var clear = Find<Button>(content, "ResultSortClearSecondary");
        await UiTestHost.WaitForAsync(() => list.IsKeyboardFocusWithin && content.Bounds.Width > 0);
        Assert.Equal("1. Team  (Asc)", Assert.Single(list.Items));
        await TabToAsync(list, thenBy);
        AddKey("Score");
        await ui.WaitForRows(2, 0, 1, 3);
        Press(thenBy, Key.Escape, PhysicalKey.Escape);
        await UiTestHost.WaitForAsync(() => !sortKeys.Flyout!.IsOpen && sortKeys.IsFocused);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(ui.Window, "results-multi-sort-700.png", shell.ContentRoot)));
        await ui.ScrollToLastRowAsync();
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(ui.Window, "results-multi-sort-700-scrolled.png", shell.ContentRoot)));
        Press(sortKeys, Key.Space, PhysicalKey.Space);
        await UiTestHost.WaitForAsync(() => list.IsKeyboardFocusWithin);
        await TabToAsync(list, thenBy);
        AddKey("When");
        Assert.Equal([new("Team"), new("Score"), new ResultSortCriterion("When")], runspace.ActiveResultSort);

        // Modify the second key, leaving both the first and third key intact.
        await TabToAsync(thenBy, list);
        Press(list, Key.Up, PhysicalKey.ArrowUp);
        Assert.Equal(1, list.SelectedIndex);
        await TabToAsync(list, flip);
        Press(flip, Key.Space, PhysicalKey.Space);
        await ui.WaitForRows(0, 2, 3, 1);
        Assert.Equal([new("Team"), new("Score", true), new ResultSortCriterion("When")], runspace.ActiveResultSort);
        await TabToAsync(flip, earlier);
        Press(earlier, Key.Space, PhysicalKey.Space);
        await ui.WaitForRows(0, 3, 2, 1);
        Assert.Equal("Score", runspace.SelectedResultSortColumn);
        Assert.True(runspace.IsResultSortDescending);
        Assert.Same(selected, runspace.SelectedResultRow);
        Assert.Same(inspector, runspace.SelectedInspectorTarget);

        var toolbarBounds = new Rect(toolbar.TranslatePoint(default, ui.Window)!.Value, toolbar.Bounds.Size);
        foreach (var name in new[] { "ResultGroupingComboBox", "ResultSortComboBox", "ResultSortDirectionToggle",
                     "ResultSortKeysButton", "ResultHierarchicalToggle", "TraceResultsToggle" })
        {
            var control = ui.Control<Control>(name);
            var bounds = new Rect(control.TranslatePoint(default, ui.Window)!.Value, control.Bounds.Size);
            Assert.True(toolbarBounds.Inflate(1).Contains(bounds), name);
            Assert.InRange(bounds.Center.Y - toolbarBounds.Center.Y, -2, 2);
        }
        Assert.Equal(new Size(700, 560), ui.Window.ClientSize);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(ui.Window, "results-multi-sort-keys-700.png", shell.ContentRoot)));
        Press(list, Key.Escape, PhysicalKey.Escape);
        await UiTestHost.WaitForAsync(() => !sortKeys.Flyout!.IsOpen && sortKeys.IsFocused);

        await ui.RunAsync(runspace);
        await ui.WaitForRows(0, 3, 2, 1);
        Assert.Null(runspace.SelectedResultRow);
        Assert.Same(runspace.ResultRows[0], runspace.SelectedInspectorTarget?.RawValue);
        await ui.RevealRowAsync(2);
        Click(ui.Row(2));
        await UiTestHost.WaitForAsync(() => ui.Row(2)?.IsSelected == true &&
            ReferenceEquals(runspace.CurrentInspectorRawValue, runspace.ResultRows[2]) &&
            runspace.InspectorEntries.Any(entry => entry.Name == "Score" && entry.DisplayValue == "3"));
        Assert.NotSame(selected, runspace.SelectedResultRow);
        Assert.Equal("3", runspace.SelectedResultRow?["Score"]);

        await shell.ViewModel.NewRunspaceCommand.ExecuteAsync(null);
        var other = Assert.IsType<RunspaceTabViewModel>(shell.ViewModel.SelectedRunspace);
        await ui.RunAsync(other);
        Assert.Equal(new ResultSortCriterion("Type"), Assert.Single(other.ActiveResultSort));
        shell.ViewModel.SelectedRunspace = runspace;
        await ui.WaitForRows(0, 3, 2, 1);
        Assert.True(ui.Row(2).IsSelected);

        Click(sortKeys);
        await UiTestHost.WaitForAsync(() => sortKeys.Flyout!.IsOpen && list.IsKeyboardFocusWithin);
        await TabToAsync(list, clear);
        Press(clear, Key.Space, PhysicalKey.Space);
        Assert.Equal(new ResultSortCriterion("Score", true), Assert.Single(runspace.ActiveResultSort));
        await UiTestHost.WaitForAsync(() => list.IsKeyboardFocusWithin);

        void AddKey(string name)
        {
            Assert.True(thenBy.IsFocused);
            var attempts = thenBy.Items.Count;
            while (!Equals(thenBy.SelectedItem, name) && attempts-- > 0)
            {
                Press(thenBy, Key.Down, PhysicalKey.ArrowDown);
            }
            Assert.Equal(name, thenBy.SelectedItem);
            Press(thenBy, Key.Tab, PhysicalKey.Tab);
            Assert.True(add.IsFocused);
            Press(add, Key.Space, PhysicalKey.Space);
        }
    }

    [AvaloniaFact]
    public async Task HeaderShiftClickAddsAndReversesButShiftDragOnlyResizesAndGroupsKeepTypedChildren()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var ui = new Surface(shell);
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        await ui.RunAsync(runspace);
        ui.ShowTeamAndScore(runspace);
        await UiTestHost.WaitForAsync(() => ui.Header("Score") is { Bounds.Width: > 0 });
        Click(ui.Header("Team")!);
        Assert.True(ui.Header("Team")!.IsKeyboardFocusWithin);
        Assert.Equal(new ResultSortCriterion("Type"), Assert.Single(runspace.ActiveResultSort));
        var sort = ui.Control<ComboBox>("ResultSortComboBox");
        Assert.True(sort.Focus());
        Press(sort, Key.Down, PhysicalKey.ArrowDown);
        await ui.WaitForRows(0, 2, 1, 3);
        Click(ui.Header("Score")!, RawInputModifiers.Shift);
        await ui.WaitForRows(2, 0, 1, 3);
        Assert.Equal([new("Team"), new ResultSortCriterion("Score")], runspace.ActiveResultSort);
        Assert.Equal(ListSortDirection.Ascending, ui.Header("Score")!.SortDirection);
        Click(ui.Header("Score")!, RawInputModifiers.Shift);
        await ui.WaitForRows(0, 2, 3, 1);
        Assert.Equal(ListSortDirection.Descending, ui.Header("Score")!.SortDirection);

        var grip = ui.Header("Team")!.GetVisualDescendants().OfType<Thumb>().Single(thumb => thumb.Name == "PART_Resizer");
        var start = grip.TranslatePoint(new Point(grip.Bounds.Width / 2, grip.Bounds.Height / 2), ui.Window)!.Value;
        var priorWidth = ui.Header("Team")!.Bounds.Width;
        ui.Window.MouseDown(start, MouseButton.Left, RawInputModifiers.Shift);
        ui.Window.MouseMove(start + new Vector(18, 0), RawInputModifiers.LeftMouseButton | RawInputModifiers.Shift);
        ui.Window.MouseUp(start + new Vector(18, 0), MouseButton.Left, RawInputModifiers.Shift);
        await UiTestHost.WaitForAsync(() => ui.Header("Team")!.Bounds.Width >= priorWidth + 17);
        Assert.Equal([new("Team"), new ResultSortCriterion("Score", true)], runspace.ActiveResultSort);

        runspace.SelectedResultGrouping = "Team";
        var source = runspace.GroupedResultsTreeSource!;
        source.Expand(0);
        source.Expand(1);
        await UiTestHost.WaitForAsync(() => ui.Row(2)?.IsEffectivelyVisible == true);
        Assert.Equal([0, 2, 3, 1], ChildOrder());
        Click(ui.Header("Score")!, RawInputModifiers.Shift);
        await UiTestHost.WaitForAsync(() => ChildOrder().SequenceEqual([2, 0, 1, 3]));
        Assert.Equal(["A", "B"], runspace.GroupedResultsTreeSource!.Items.Select(node => node.GroupKey).ToArray());

        int[] ChildOrder() => runspace.GroupedResultsTreeSource!.Rows.OfType<HierarchicalRow<ResultTreeNodeViewModel>>()
            .Where(row => row.Model.Row is not null).Select(row => row.Model.Row!.OutputIndex).ToArray();
    }

    [AvaloniaFact]
    public async Task ShiftSortKeepsScrolledHeaderFocusedForTheNextResizeKey()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var ui = new Surface(shell);
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        await ui.RunAsync(runspace);
        ui.ShowTeamAndScore(runspace);
        var body = Find<ScrollViewer>(ui.Grid, "PART_ScrollViewer");
        var headerViewer = Find<ScrollViewer>(ui.Grid, "PART_HeaderScrollViewer");
        ui.Grid.Source!.Columns.SetColumnWidth(1, new GridLength(224));
        await UiTestHost.WaitForAsync(() => ui.Header("Score")?.Bounds.Width == 224 && body.Extent.Width > body.Viewport.Width);
        var wheelPoint = body.TranslatePoint(new Point(40, 30), ui.Window)!.Value;
        ui.Window.MouseWheel(wheelPoint, new Vector(-1, 0));
        await UiTestHost.WaitForAsync(() => body.Offset.X > 0 && headerViewer.Offset.X == body.Offset.X);
        var offset = body.Offset.X;
        var source = ui.Grid.Source;
        var score = ui.Header("Score")!;
        var position = score.TranslatePoint(default, headerViewer)!.Value.X;
        Assert.True(position >= 0 && position + score.Bounds.Width > headerViewer.Viewport.Width);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(ui.Window, "results-multi-sort-focus-before-700.png", shell.ContentRoot)));
        Click(score, RawInputModifiers.Shift);
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
        Assert.Equal(offset, body.Offset.X);
        Assert.Equal(offset, headerViewer.Offset.X);
        // Alt+Right is the next input, without refocusing the grid or header.
        Press(ui.Window, Key.Right, PhysicalKey.ArrowRight, RawInputModifiers.Alt);
        Assert.NotSame(source, ui.Grid.Source);
        Assert.Equal([new("Type"), new ResultSortCriterion("Score")], runspace.ActiveResultSort);
        Assert.Equal(240, ui.Grid.Source!.Columns[1].Width.Value);
        await UiTestHost.WaitForAsync(() => ui.Header("Score")?.Bounds.Width == 240);
        Assert.True(ui.Header("Score")!.IsFocused);
        Assert.Equal(156, ui.Header("Team")!.Bounds.Width);
        Assert.Equal(offset, body.Offset.X);
        Assert.Equal(offset, headerViewer.Offset.X);
        Assert.Equal(position, ui.Header("Score")!.TranslatePoint(default, headerViewer)!.Value.X);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(ui.Window, "results-multi-sort-focus-resize-700.png", shell.ContentRoot)));
    }

    [AvaloniaFact]
    public async Task ThenByDraftDoesNotCrossRunspacesOrChangeSortUntilAdd()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var ui = new Surface(shell);
        var first = Assert.Single(shell.ViewModel.Runspaces);
        await ui.RunAsync(first);
        await shell.ViewModel.NewRunspaceCommand.ExecuteAsync(null);
        var second = Assert.IsType<RunspaceTabViewModel>(shell.ViewModel.SelectedRunspace);
        await ui.RunAsync(second);
        shell.ViewModel.SelectedRunspace = first;
        await UiTestHost.WaitForAsync(() => ReferenceEquals(ui.Grid.Source, first.GroupedResultsTreeSource));
        var sortKeys = ui.Control<Button>("ResultSortKeysButton");
        var flyout = Assert.IsType<Flyout>(sortKeys.Flyout);
        var content = Assert.IsType<StackPanel>(flyout.Content);
        var keys = Find<ListBox>(content, "ResultSortKeyList");
        var thenBy = Find<ComboBox>(content, "ResultThenByComboBox");
        var add = Find<Button>(content, "ResultSortKeyAdd");

        await OpenAsync();
        ChooseScore();
        Assert.True(add.IsEnabled);
        Assert.Equal(new ResultSortCriterion("Type"), Assert.Single(first.ActiveResultSort));
        Press(thenBy, Key.Escape, PhysicalKey.Escape);
        await UiTestHost.WaitForAsync(() => !flyout.IsOpen);

        shell.ViewModel.SelectedRunspace = second;
        await UiTestHost.WaitForAsync(() => ReferenceEquals(ui.Grid.Source, second.GroupedResultsTreeSource));
        await OpenAsync();
        Assert.Null(thenBy.SelectedItem);
        Assert.False(add.IsEnabled);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(ui.Window, "results-multi-sort-then-by-reset-700.png", shell.ContentRoot)));
        ChooseScore();
        Assert.Equal(new ResultSortCriterion("Type"), Assert.Single(second.ActiveResultSort));
        Press(thenBy, Key.Tab, PhysicalKey.Tab);
        Assert.True(add.IsFocused);
        Press(add, Key.Space, PhysicalKey.Space);
        Assert.Equal([new("Type"), new ResultSortCriterion("Score")], second.ActiveResultSort);
        Assert.Equal(new ResultSortCriterion("Type"), Assert.Single(first.ActiveResultSort));

        shell.ViewModel.SelectedRunspace = first;
        await UiTestHost.WaitForAsync(() => !flyout.IsOpen && ReferenceEquals(ui.Grid.Source, first.GroupedResultsTreeSource));
        await OpenAsync();
        Assert.Null(thenBy.SelectedItem);
        Assert.False(add.IsEnabled);
        Assert.Equal("1. Output class  (Asc)", Assert.Single(keys.Items));

        async Task OpenAsync()
        {
            Click(sortKeys);
            await UiTestHost.WaitForAsync(() => flyout.IsOpen && keys.IsKeyboardFocusWithin);
        }

        void ChooseScore()
        {
            Press(keys, Key.Tab, PhysicalKey.Tab); // The current key's direction.
            Press(keys, Key.Tab, PhysicalKey.Tab); // Then by.
            Assert.True(thenBy.IsFocused);
            var steps = thenBy.Items.Count;
            while (!Equals(thenBy.SelectedItem, "Score") && steps-- > 0)
            {
                Press(thenBy, Key.Down, PhysicalKey.ArrowDown);
            }
            Assert.Equal("Score", thenBy.SelectedItem);
        }
    }

    [AvaloniaTheory]
    [InlineData("focus")]
    [InlineData("source")]
    [InlineData("runspace")]
    public async Task HeaderFocusRequestCannotWinAfterNewerFocusOrSourceChanges(string supersededBy)
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var ui = new Surface(shell);
        var first = Assert.Single(shell.ViewModel.Runspaces);
        await ui.RunAsync(first);
        ui.ShowTeamAndScore(first);
        var second = first;
        if (supersededBy == "runspace")
        {
            await shell.ViewModel.NewRunspaceCommand.ExecuteAsync(null);
            second = Assert.IsType<RunspaceTabViewModel>(shell.ViewModel.SelectedRunspace);
            await ui.RunAsync(second);
            ui.ShowTeamAndScore(second);
            shell.ViewModel.SelectedRunspace = first;
        }

        await UiTestHost.WaitForAsync(() => ReferenceEquals(ui.Grid.Source, first.GroupedResultsTreeSource) &&
            ui.Header("Score")?.Bounds.Width > 0);
        var command = ui.Control<TextBox>("CommandBox");
        Click(ui.Header("Score")!, RawInputModifiers.Shift);
        var sorted = first.GroupedResultsTreeSource;
        Assert.Equal("Score", first.ActiveResultSort[1].Column);
        // Supersede the queued focus request before layout can realize its destination.
        if (supersededBy == "focus")
        {
            Assert.True(command.Focus());
        }
        else if (supersededBy == "source")
        {
            first.IsResultSortDescending = true;
            Assert.NotSame(sorted, first.GroupedResultsTreeSource);
        }
        else
        {
            shell.ViewModel.SelectedRunspace = second;
            shell.ViewModel.SelectedRunspace = first;
        }

        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
        Assert.Same(first.GroupedResultsTreeSource, ui.Grid.Source);
        Assert.False(ui.Header("Score")!.IsKeyboardFocusWithin);
        if (supersededBy == "focus")
        {
            Assert.True(command.IsFocused);
        }
        else if (supersededBy == "runspace")
        {
            Assert.Equal(new ResultSortCriterion("Type"), Assert.Single(second.ActiveResultSort));
        }
    }

    [AvaloniaFact]
    public async Task RerunDoesNotInferIdentityFromIdenticalTruncatedCells()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var ui = new Surface(shell);
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        const string command = """
            $psaSortReplay++
            [pscustomobject]@{ Team = 'first'; Score = 1 }
            [pscustomobject]@{ Team = 'changing'; Score = 2; Items = @('one','two','three','four','five',("tail-" + $psaSortReplay)) }
            """;
        await ui.RunAsync(runspace, command, 2);
        ui.ShowTeamAndScore(runspace);
        runspace.SetResultSort([new("Team"), new("Score", true)]);
        await ui.WaitForRows(1, 0);
        Click(ui.Row(1));
        await UiTestHost.WaitForAsync(() => ReferenceEquals(runspace.CurrentInspectorRawValue, runspace.ResultRows[1]));
        var prior = Assert.IsType<ResultTableRow>(runspace.SelectedResultRow);
        Assert.Equal("one, two, three, four, five", prior["Items"]);

        await ui.RunAsync(runspace, command, 2);
        var fresh = Assert.Single(runspace.VisibleResultRows, row => row.OutputIndex == prior.OutputIndex);
        Assert.Equal(prior.Cells.OrderBy(cell => cell.Key).ToArray(), fresh.Cells.OrderBy(cell => cell.Key).ToArray());
        Assert.Equal("tail-1", Tail(prior));
        Assert.Equal("tail-2", Tail(fresh));
        Assert.Null(runspace.SelectedResultRow);
        Assert.Same(runspace.ResultRows[0], runspace.SelectedInspectorTarget?.RawValue);
        Assert.Equal([new("Team"), new ResultSortCriterion("Score", true)], runspace.ActiveResultSort);

        static object? Tail(ResultTableRow row) =>
            Assert.IsAssignableFrom<IList>(PSObject.AsPSObject(row.Source!).Properties["Items"].Value)[5];
    }

    [AvaloniaFact]
    public async Task RerunDoesNotRetargetChangedOutputAtTheSameOrdinal()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var ui = new Surface(shell);
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        const string command = """
            $psaSortReplay++
            [pscustomobject]@{ Team = 'first'; Score = 1 }
            [pscustomobject]@{ Team = 'changing'; Score = $psaSortReplay }
            """;
        await ui.RunAsync(runspace, command, 2);
        ui.ShowTeamAndScore(runspace);
        await UiTestHost.WaitForAsync(() => ui.Row(1)?.Bounds.Height > 0);
        Click(ui.Row(1));
        await UiTestHost.WaitForAsync(() => ReferenceEquals(runspace.CurrentInspectorRawValue, runspace.ResultRows[1]));
        var prior = runspace.CurrentInspectorRawValue;
        await ui.RunAsync(runspace, command, 2);
        Assert.Null(runspace.SelectedResultRow);
        Assert.NotSame(prior, runspace.SelectedInspectorTarget?.RawValue);
        Assert.NotSame(runspace.ResultRows[1], runspace.SelectedInspectorTarget?.RawValue);
    }

    private static T Find<T>(Visual root, string name) where T : Control =>
        UiTestHost.FindRequiredDescendant<T>(root, name);

    private static void Press(Control control, Key key, PhysicalKey physicalKey, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        var top = TopLevel.GetTopLevel(control)!;
        top.KeyPress(key, modifiers, physicalKey, null);
        top.KeyRelease(key, modifiers, physicalKey, null);
    }

    private static async Task TabToAsync(Control from, Control target)
    {
        for (var i = 0; i < 9 && !target.IsKeyboardFocusWithin; i++)
        {
            Press(from, Key.Tab, PhysicalKey.Tab);
            await Task.Yield();
        }
        Assert.True(target.IsKeyboardFocusWithin, target.Name);
    }

    private static void Click(Control control, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        var top = TopLevel.GetTopLevel(control)!;
        var point = control.TranslatePoint(new Point(Math.Min(28, control.Bounds.Width / 2), control.Bounds.Height / 2), top)!.Value;
        top.MouseDown(point, MouseButton.Left, modifiers);
        top.MouseUp(point, MouseButton.Left, modifiers);
    }

    private sealed class Surface
    {
        private readonly UiShellHandle _shell;
        private readonly RunspaceWorkspaceView _workspace;
        private readonly TreeDataGrid _grid;

        public Surface(UiShellHandle shell)
        {
            _shell = shell;
            Window.Width = Window.MinWidth;
            Window.Height = Window.MinHeight;
            _workspace = UiTestHost.FindRequiredDescendant<RunspaceWorkspaceView>(Window);
            _grid = Control<TreeDataGrid>("ResultsTreeGrid");
        }

        public Window Window => _shell.Window;
        public TreeDataGrid Grid => _grid;
        public T Control<T>(string name) where T : Control => _workspace.FindControl<T>(name)!;
        private IEnumerable<TreeDataGridRow> Rows() => _grid.GetVisualDescendants().OfType<TreeDataGridRow>()
            .Where(row => row.IsEffectivelyVisible && row.Bounds.Height > 0 && row.Model is ResultTreeNodeViewModel { Row: not null });
        public TreeDataGridRow Row(int index) => Rows().FirstOrDefault(row => ((ResultTreeNodeViewModel)row.Model!).Row!.OutputIndex == index)!;
        public TreeDataGridColumnHeader? Header(string name) => _grid.GetVisualDescendants().OfType<TreeDataGridColumnHeader>()
            .FirstOrDefault(header => header.IsEffectivelyVisible && Equals(header.Header, name));
        public Task WaitForRows(params int[] order) => UiTestHost.WaitForAsync(() => _grid.Rows?
            .Select(row => (row.Model as ResultTreeNodeViewModel)?.Row)
            .OfType<ResultTableRow>().Select(row => row.OutputIndex).SequenceEqual(order) == true);

        public void ShowTeamAndScore(RunspaceTabViewModel runspace)
        {
            runspace.SelectedResultGrouping = RunspaceTabViewModel.NoResultGrouping;
            _shell.ViewModel.SetGroupedResultColumnVisible(runspace, "Type", false);
            _shell.ViewModel.SetGroupedResultColumnVisible(runspace, "When", false);
            var columns = runspace.GroupedResultsTreeSource!.Columns;
            columns.SetColumnWidth(0, new GridLength(156));
            columns.SetColumnWidth(1, new GridLength(96));
        }

        public async Task ScrollToLastRowAsync()
        {
            var viewer = Find<ScrollViewer>(_grid, "PART_ScrollViewer");
            var origin = viewer.TranslatePoint(default, Window)!.Value;
            var point = origin + new Vector(45, viewer.Bounds.Height / 2);
            Window.MouseWheel(point, new Vector(0, -1));
            await UiTestHost.WaitForAsync(() => Row(3) is { } last &&
                last.TranslatePoint(new Point(0, last.Bounds.Height), Window) is { } bottom &&
                bottom.Y <= origin.Y + viewer.Viewport.Height + 0.5 &&
                last.TranslatePoint(default, Window) is { } top && top.Y >= origin.Y);
        }

        public async Task RevealRowAsync(int outputIndex)
        {
            var position = _grid.Rows!.Select((row, index) => (row.Model, index)).Single(item =>
                item.Model is ResultTreeNodeViewModel { Row.OutputIndex: var actual } && actual == outputIndex).index;
            _grid.RowsPresenter!.BringIntoView(position);
            var viewer = UiTestHost.FindRequiredDescendant<ScrollViewer>(_grid, "PART_ScrollViewer");
            var viewport = UiTestHost.FindRequiredDescendant<ScrollContentPresenter>(viewer, "PART_ContentPresenter");
            await UiTestHost.WaitForAsync(() => Row(outputIndex) is { } row && row.TranslatePoint(default, viewport) is { Y: >= -0.5 } point &&
                point.Y + row.Bounds.Height <= viewport.Bounds.Height + 0.5);
        }

        public async Task RunAsync(RunspaceTabViewModel runspace, string command = Fixture, int count = 4)
        {
            runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.ResultsExplorer;
            var source = runspace.GroupedResultsTreeSource;
            runspace.CommandText = command;
            await _shell.ViewModel.RunCommandCommand.ExecuteAsync(null);
            await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.VisibleResultRows.Count == count &&
                runspace.TableProjectionRequest is null &&
                !ReferenceEquals(runspace.GroupedResultsTreeSource, source) && ReferenceEquals(_grid.Source, runspace.GroupedResultsTreeSource));
        }
    }
}
