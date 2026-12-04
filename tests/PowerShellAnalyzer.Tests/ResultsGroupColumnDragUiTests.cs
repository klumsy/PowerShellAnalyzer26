using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Tests;

public sealed class ResultsGroupColumnDragUiTests
{
    private const string Fixture = """
        [pscustomobject]@{Team='Harbor'; State='Ready'; Score=20}
        [pscustomobject]@{Team='Harbor'; State='Hold';  Score=3}
        [pscustomobject]@{Team='Relay';  State='Ready'; Score=9}
        """;

    [AvaloniaFact]
    public async Task HeaderDropReordersColumnsWithoutRebuildingRowsAndKeyboardFollowsTheMovedColumn()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var ui = new Surface(shell);
        var vm = shell.ViewModel;
        var owner = vm.SelectedRunspace!;
        await ui.RunAsync(owner);
        owner.SetResultGroupingKeys(["Team"]);
        owner.SelectedResultSortColumn = "Score";
        var source = owner.GroupedResultsTreeSource!;
        source.Expand(0);
        source.RowSelection!.SelectedIndex = new IndexPath(0, 0);
        await UiTestHost.WaitForAsync(() => owner.SelectedResultRow is not null && owner.SelectedInspectorTarget is not null);
        var group = source.Items.First();
        var record = source.RowSelection.SelectedItem;
        var inspector = owner.SelectedInspectorTarget;
        var selectedPath = source.RowSelection.SelectedIndex;
        var width = new GridLength(197);
        source.Columns.SetColumnWidth(source.Columns.Count - 1, width);
        Assert.Equal("Score", source.Columns[^1].Tag);
        var initialHeight = ui.Grid.Bounds.Height;

        await ui.StartDragAsync("Score");
        var first = await ui.HeaderAsync("Output class");
        var start = first.TranslatePoint(new Point(12, first.Bounds.Height / 2), ui.Window)!.Value;
        ui.Window.MouseMove(start, RawInputModifiers.LeftMouseButton);
        Assert.True(first.Classes.Contains("column-drop-before"));
        Assert.Equal("Move Score before Output class", ui.View.FindControl<TextBlock>("ResultGroupingDragHint")!.Text);
        Assert.Equal(initialHeight, ui.Grid.Bounds.Height);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(ui.Window, "results-column-reorder-drag.png", shell.ContentRoot)));
        ui.Window.MouseUp(start, MouseButton.Left);
        await UiTestHost.WaitForAsync(() => Headers().SequenceEqual(["Score", "Output class", "Team", "State"]));
        Assert.DoesNotContain("column-drop-before", first.Classes);
        Assert.Same(group, owner.GroupedResultsTreeSource.Items.First());
        Assert.Same(record, owner.GroupedResultsTreeSource.RowSelection!.SelectedItem);
        Assert.Equal(selectedPath, owner.GroupedResultsTreeSource.RowSelection.SelectedIndex);
        Assert.Same(inspector, owner.SelectedInspectorTarget);
        Assert.Equal("Team", Assert.Single(owner.AuthoredResultGroupKeys));
        Assert.Equal("Score", owner.SelectedResultSortColumn);
        Assert.Equal(width, owner.GroupedResultsTreeSource.Columns[0].Width);

        TreeDataGridRow? selectedRow = null;
        await UiTestHost.WaitForAsync(() => (selectedRow = ui.Grid.GetVisualDescendants().OfType<TreeDataGridRow>()
            .FirstOrDefault(row => row.IsEffectivelyVisible && ReferenceEquals(row.Model, record)))?.TryGetCell(0) is not null);
        Assert.True(selectedRow!.TryGetCell(0)!.Focus());
        ui.Window.KeyPress(Key.C, RawInputModifiers.Control, PhysicalKey.C, null);
        Assert.Equal(string.Join('\t', owner.GetDisplayedGroupedResultColumns().Select(key => record!.Row![key])),
            await ui.Window.Clipboard!.TryGetTextAsync());

        var score = await ui.HeaderAsync("Score");
        Assert.True(score.Focus());
        ui.Window.KeyPress(Key.Right, RawInputModifiers.Alt | RawInputModifiers.Shift, PhysicalKey.ArrowRight, null);
        ui.Window.KeyRelease(Key.Right, RawInputModifiers.Alt | RawInputModifiers.Shift, PhysicalKey.ArrowRight, null);
        await UiTestHost.WaitForAsync(() => Headers().SequenceEqual(["Output class", "Score", "Team", "State"]) &&
            ui.Grid.GetVisualDescendants().OfType<TreeDataGridColumnHeader>().Any(header => Equals(header.Header, "Score") && header.IsFocused));
        Assert.Same(record, owner.GroupedResultsTreeSource.RowSelection!.SelectedItem);
        Assert.Same(inspector, owner.SelectedInspectorTarget);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(ui.Window, "results-column-reorder-keyboard.png", shell.ContentRoot)));

        vm.SetGroupedResultColumnVisible(owner, "Score", visible: false);
        Assert.Equal(["Output class", "Team", "State"], Headers());
        vm.SetGroupedResultColumnVisible(owner, "Score", visible: true);
        Assert.Equal(["Output class", "Score", "Team", "State"], Headers());
        await vm.NewRunspaceCommand.ExecuteAsync(null);
        var other = vm.SelectedRunspace!;
        await ui.RunAsync(other);
        Assert.Equal(["Output class", "Team", "State", "Score"], Headers());
        vm.SelectedRunspace = owner;
        await ui.RunAsync(owner);
        Assert.Equal(["Output class", "Score", "Team", "State"], Headers());

        var headerForMenu = await ui.HeaderAsync("Score");
        Assert.True(headerForMenu.Focus());
        ui.Window.KeyPress(Key.F10, RawInputModifiers.Shift, PhysicalKey.F10, null);
        ui.Window.KeyRelease(Key.F10, RawInputModifiers.None, PhysicalKey.F10, null);
        await UiTestHost.WaitForAsync(() => ui.Grid.ContextMenu?.IsOpen == true);
        var reset = Assert.Single(ui.Grid.ContextMenu!.Items.OfType<MenuItem>(), item => Equals(item.Header, "Reset Column Order"));
        await UiTestHost.WaitForAsync(() => reset.IsEffectivelyVisible && reset.Bounds.Width > 0);
        var resetHost = TopLevel.GetTopLevel(reset)!;
        var center = reset.TranslatePoint(new Point(reset.Bounds.Width / 2, reset.Bounds.Height / 2), resetHost)!.Value;
        resetHost.MouseDown(center, MouseButton.Left);
        resetHost.MouseUp(center, MouseButton.Left);
        await UiTestHost.WaitForAsync(() => Headers().SequenceEqual(["Output class", "Team", "State", "Score"]));
        Assert.Equal(width, owner.GroupedResultsTreeSource!.Columns[^1].Width);

        string[] Headers() => ui.Grid.Source?.Columns.Select(column => (string)column.Header!).ToArray() ?? [];
    }

    [AvaloniaFact]
    public async Task KeyboardKeepsTheMovedHeaderFocusedWhenItCrossesTheCompactViewport()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var ui = new Surface(shell, 700);
        var owner = shell.ViewModel.SelectedRunspace!;
        await ui.RunAsync(owner);
        owner.GroupedResultsTreeSource!.Expand(0);
        owner.GroupedResultsTreeSource.RowSelection!.SelectedIndex = new IndexPath(0, 0);
        var selected = owner.GroupedResultsTreeSource.RowSelection.SelectedItem;
        var header = await ui.HeaderAsync("Output class");
        Assert.True(header.Focus());
        const RawInputModifiers gesture = RawInputModifiers.Alt | RawInputModifiers.Shift;
        for (var expectedIndex = 1; expectedIndex <= 3; expectedIndex++)
        {
            var index = expectedIndex;
            ui.Window.KeyPress(Key.Right, gesture, PhysicalKey.ArrowRight, null);
            ui.Window.KeyRelease(Key.Right, gesture, PhysicalKey.ArrowRight, null);
            await UiTestHost.WaitForAsync(() => ui.Grid.GetVisualDescendants().OfType<TreeDataGridColumnHeader>()
                .Any(item => item.IsFocused && Equals(item.Header, "Output class") && item.ColumnIndex == index));
        }

        var viewer = UiTestHost.FindRequiredDescendant<ScrollViewer>(ui.Grid, "PART_HeaderScrollViewer");
        Assert.True(viewer.Offset.X > 0);
        Assert.Equal(700, ui.Window.ClientSize.Width);
        Assert.Equal(["Team", "State", "Score", "Output class"], ui.Grid.Source!.Columns.Select(column => (string)column.Header!).ToArray());
        Assert.NotNull(selected);
        Assert.Same(selected, owner.GroupedResultsTreeSource!.RowSelection!.SelectedItem);
        var source = ui.Grid.Source;
        ui.Window.KeyPress(Key.Right, gesture, PhysicalKey.ArrowRight, null);
        Assert.Same(source, ui.Grid.Source);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(ui.Window, "results-column-reorder-compact.png", shell.ContentRoot)));
    }

    [AvaloniaFact]
    public async Task DropMakesAColumnFirstOrAppendsItWithoutChangingSelectionOrLayout()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var ui = new Surface(shell);
        var owner = shell.ViewModel.SelectedRunspace!;
        await ui.RunAsync(owner);
        owner.SelectedResultGrouping = RunspaceTabViewModel.NoResultGrouping;
        TreeDataGridRow? first = null;
        await UiTestHost.WaitForAsync(() => (first = ui.Grid.GetVisualDescendants().OfType<TreeDataGridRow>().FirstOrDefault(row =>
            row.IsEffectivelyVisible && row.Model is ResultTreeNodeViewModel { Row.OutputIndex: 0 })) is not null);
        ui.Click(ui.Center(first!.TryGetCell(0)!));
        await UiTestHost.WaitForAsync(() => owner.SelectedResultRow is not null && owner.SelectedInspectorTarget is not null);
        var selected = owner.SelectedResultRow;
        var inspector = owner.SelectedInspectorTarget;
        var toolbar = ui.View.FindControl<Grid>("ResultsExplorerToolbar")!;
        var height = toolbar.Bounds.Height;
        Assert.True(ui.Primary.GetValue(ToolTip.ServiceEnabledProperty));

        await ui.StartDragAsync("Team");
        ui.MoveTo(ui.Primary);
        Assert.True(ui.Primary.Classes.Contains("group-drop-target"));
        Assert.False(ui.Primary.GetValue(ToolTip.ServiceEnabledProperty));
        Assert.False(ui.Add.GetValue(ToolTip.ServiceEnabledProperty));
        Assert.False(ui.Add.Classes.Contains("group-drop-target"));
        Assert.Equal(height, toolbar.Bounds.Height);
        var hint = Assert.IsType<TextBlock>(ui.View.FindControl<TextBlock>("ResultGroupingDragHint"));
        Assert.Equal("Put Team first", hint.Text);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(ui.Window, "results-group-drag-primary.png", shell.ContentRoot)));
        ui.ReleaseAt(ui.Primary);
        Assert.Equal(["Team"], owner.AuthoredResultGroupKeys);
        Assert.False(hint.IsEffectivelyVisible);
        Assert.False(ui.Primary.IsDropDownOpen);
        Assert.True(ui.Primary.GetValue(ToolTip.ServiceEnabledProperty));

        await ui.StartDragAsync("State");
        ui.MoveTo(ui.Add);
        Assert.True(ui.Add.Classes.Contains("group-drop-target"));
        Assert.Equal("Add State as the next group", hint.Text);
        ui.ReleaseAt(ui.Add);
        Assert.Equal(["Team", "State"], owner.AuthoredResultGroupKeys);
        Assert.False(ui.Add.Flyout!.IsOpen);
        Assert.Equal(["Hold", "Ready"], owner.GroupedResultsTreeSource!.Items.First().Children.Select(node => node.GroupKey));

        await ui.StartDragAsync("State");
        ui.MoveTo(ui.Primary);
        ui.ReleaseAt(ui.Primary);
        Assert.Equal(["State", "Team"], owner.AuthoredResultGroupKeys);
        Assert.Same(selected, owner.SelectedResultRow);
        Assert.Same(inspector, owner.SelectedInspectorTarget);
    }

    [AvaloniaFact]
    public async Task ReleaseOutsideEscapeAndAReplacedRunspaceDoNotApplyTheDrop()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var ui = new Surface(shell);
        var owner = shell.ViewModel.SelectedRunspace!;
        await ui.RunAsync(owner);
        var before = owner.AuthoredResultGroupKeys.ToArray();

        await ui.StartDragAsync("Team");
        ui.MoveTo(ui.Add);
        Assert.True(ui.Add.Classes.Contains("group-drop-target"));
        ui.ReleaseAt(ui.View.FindControl<TextBlock>("ResultsExplorerSummary")!);
        Assert.Equal(before, owner.AuthoredResultGroupKeys);
        Assert.False(ui.Add.Classes.Contains("group-drop-target"));
        Assert.True(ui.Add.GetValue(ToolTip.ServiceEnabledProperty));

        await ui.StartDragAsync("Team");
        ui.MoveTo(ui.Add);
        ui.Window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        ui.Window.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        ui.ReleaseAt(ui.Add);
        Assert.Equal(before, owner.AuthoredResultGroupKeys);
        Assert.False(ui.Add.Flyout!.IsOpen);

        await ui.StartDragAsync("Team");
        ui.MoveTo(ui.Add);
        await shell.ViewModel.NewRunspaceCommand.ExecuteAsync(null);
        var other = shell.ViewModel.SelectedRunspace!;
        await ui.RunAsync(other);
        shell.ViewModel.SelectedRunspace = owner;
        ui.ReleaseAt(ui.Add);
        Assert.Equal(before, owner.AuthoredResultGroupKeys);
        Assert.Equal(before, other.AuthoredResultGroupKeys);
        Assert.False(ui.Add.Classes.Contains("group-drop-target"));
    }

    [AvaloniaFact]
    public async Task CompactToolbarAcceptsASecondKeyWithoutDuplicatingTheFirst()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var ui = new Surface(shell, 700);
        var owner = shell.ViewModel.SelectedRunspace!;
        await ui.RunAsync(owner);
        shell.ViewModel.SetGroupedResultColumnVisible(owner, ResultTableColumn.OutputClassKey, visible: false);
        shell.ViewModel.SetGroupedResultColumnVisible(owner, "Score", visible: false);
        owner.SetResultGroupingKeys(["Team"]);
        Assert.Equal(700, ui.Window.ClientSize.Width);

        await ui.StartDragAsync("Team");
        ui.MoveTo(ui.Add);
        Assert.False(ui.Add.Classes.Contains("group-drop-target"));
        ui.ReleaseAt(ui.Add);
        Assert.Equal("Team", Assert.Single(owner.AuthoredResultGroupKeys));

        await ui.StartDragAsync("State");
        ui.MoveTo(ui.Add);
        Assert.True(ui.Add.Classes.Contains("group-drop-target"));
        var hint = ui.View.FindControl<TextBlock>("ResultGroupingDragHint")!;
        var toolbar = ui.View.FindControl<Grid>("ResultsExplorerToolbar")!;
        Assert.InRange(ui.Center(ui.Add).Y - ui.Center(ui.Primary).Y, -2, 2);
        Assert.InRange(ui.Center(ui.Add).X, toolbar.TranslatePoint(default, ui.Window)!.Value.X, ui.Window.ClientSize.Width);
        Assert.Equal("Add State as the next group", hint.Text);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(ui.Window, "results-group-drag-compact.png", shell.ContentRoot)));
        ui.ReleaseAt(ui.Add);
        Assert.Equal(["Team", "State"], owner.AuthoredResultGroupKeys);
    }

    private sealed class Surface(UiShellHandle shell, double width = 1170)
    {
        public MainWindow Window => shell.Window;
        public RunspaceWorkspaceView View => Window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!;
        public TreeDataGrid Grid => View.FindControl<TreeDataGrid>("ResultsTreeGrid")!;
        public ComboBox Primary => View.FindControl<ComboBox>("ResultGroupingComboBox")!;
        public Button Add => View.FindControl<Button>("ResultGroupKeysButton")!;

        public async Task RunAsync(RunspaceTabViewModel owner)
        {
            Window.Width = width;
            Window.Height = 840;
            owner.SelectedWorkspaceTab = RunspaceWorkspaceTab.ResultsExplorer;
            owner.CommandText = Fixture;
            await shell.ViewModel.RunCommandCommand.ExecuteAsync(null);
            await UiTestHost.WaitForAsync(() => !owner.IsBusy && owner.VisibleResultRows.Count == 3 && Grid.IsEffectivelyVisible);
        }

        public async Task StartDragAsync(string column)
        {
            var header = await HeaderAsync(column);
            var point = header.TranslatePoint(new Point(16, header.Bounds.Height / 2), Window)!.Value;
            Window.MouseMove(point);
            Window.MouseDown(point, MouseButton.Left);
            Window.MouseMove(point - new Vector(0, 8), RawInputModifiers.LeftMouseButton);
        }

        public async Task<TreeDataGridColumnHeader> HeaderAsync(string column)
        {
            TreeDataGridColumnHeader? header = null;
            await UiTestHost.WaitForAsync(() => (header = Grid.GetVisualDescendants().OfType<TreeDataGridColumnHeader>()
                .FirstOrDefault(item => item.IsEffectivelyVisible && Equals(item.Header, column) && item.Bounds.Width >= 20)) is not null);
            return header!;
        }

        public Point Center(Control control) =>
            control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), Window)!.Value;

        public void Click(Point point)
        {
            Window.MouseMove(point);
            Window.MouseDown(point, MouseButton.Left);
            Window.MouseUp(point, MouseButton.Left);
        }

        public void MoveTo(Control control) => Window.MouseMove(Center(control), RawInputModifiers.LeftMouseButton);
        public void ReleaseAt(Control control) => Window.MouseUp(Center(control), MouseButton.Left);
    }
}
