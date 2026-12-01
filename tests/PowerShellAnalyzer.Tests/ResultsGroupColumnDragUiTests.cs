using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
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
            TreeDataGridColumnHeader? header = null;
            await UiTestHost.WaitForAsync(() => (header = Grid.GetVisualDescendants().OfType<TreeDataGridColumnHeader>()
                .FirstOrDefault(item => item.IsEffectivelyVisible && Equals(item.Header, column) && item.Bounds.Width >= 20)) is not null);
            var point = header!.TranslatePoint(new Point(16, header.Bounds.Height / 2), Window)!.Value;
            Window.MouseMove(point);
            Window.MouseDown(point, MouseButton.Left);
            Window.MouseMove(point - new Vector(0, 8), RawInputModifiers.LeftMouseButton);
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
