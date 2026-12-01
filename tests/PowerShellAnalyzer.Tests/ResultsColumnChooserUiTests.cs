using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.Tests;

public sealed class ResultsColumnChooserUiTests
{
    [AvaloniaFact]
    public async Task FilterStagesChangesAndOneApplyRetainsTheExactGroupRowAndInspector()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        shell.Window.Width = shell.Window.MinWidth;
        shell.Window.Height = shell.Window.MinHeight;
        var runspace = await PopulateAsync(shell);
        var workspace = shell.Window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!;
        var grid = workspace.FindControl<TreeDataGrid>("ResultsTreeGrid")!;
        var button = workspace.FindControl<Button>("ResultColumnChooserButton")!;
        var flyout = Assert.IsType<Flyout>(button.Flyout);
        var filter = workspace.FindControl<TextBox>("ResultColumnChooserFilter")!;
        var list = workspace.FindControl<ListBox>("ResultColumnChooserList")!;
        var count = workspace.FindControl<TextBlock>("ResultColumnChooserCount")!;
        var apply = workspace.FindControl<Button>("ResultColumnChooserApply")!;
        var original = runspace.GroupedResultsTreeSource!;
        var names = runspace.GetDisplayedGroupedResultColumns();
        var group = Assert.Single(original.Items);
        var groupRow = Assert.Single(grid.GetVisualDescendants().OfType<TreeDataGridRow>(), row => ReferenceEquals(row.Model, group));
        Click(groupRow, x: 60);
        await UiTestHost.WaitForAsync(() => groupRow.IsSelected);
        Press(shell.Window, Key.Right, PhysicalKey.ArrowRight);
        await UiTestHost.WaitForAsync(() => group.IsGroupExpanded);
        var selected = group.Children.Select((node, index) => (node, index)).Single(item => item.node.Row?.OutputIndex == 1);
        original.RowSelection!.SelectedIndex = new IndexPath(0, selected.index);
        await UiTestHost.WaitForAsync(() => runspace.SelectedResultRow?.OutputIndex == 1 &&
            ReferenceEquals(runspace.ResultRows[1], runspace.CurrentInspectorRawValue));
        var raw = runspace.CurrentInspectorRawValue;
        var selection = original.RowSelection!.SelectedItem;
        var widthIndex = Array.IndexOf(names, "LatencyMs");
        original.Columns.SetColumnWidth(widthIndex, new GridLength(197));

        Assert.True(button.Focus());
        Press(shell.Window, Key.Enter, PhysicalKey.Enter);
        await UiTestHost.WaitForAsync(() => filter.IsFocused && count.Text == $"{names.Length} of {names.Length} shown");
        await HideAsync("StationOwner", pointer: false);
        await HideAsync("CalibrationAge", pointer: true);
        Assert.Equal($"{names.Length - 2} of {names.Length} shown", count.Text);
        Assert.True(apply.IsEffectivelyEnabled);
        Assert.Same(original, grid.Source);
        Assert.Equal(names, runspace.GetDisplayedGroupedResultColumns());
        Assert.True(filter.Focus());
        filter.SelectAll();
        Press(TopLevel.GetTopLevel(filter)!, Key.Back, PhysicalKey.Backspace);
        await UiTestHost.WaitForAsync(() => list.ItemCount == names.Length &&
            list.GetVisualDescendants().OfType<ScrollViewer>().First().Offset.Y < 1);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(shell.Window, "results-columns-staged-700.png", shell.ContentRoot)));

        var publications = 0;
        runspace.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(RunspaceTabViewModel.GroupedResultsTreeSource))
            {
                publications++;
            }
        };
        Press(TopLevel.GetTopLevel(filter)!, Key.Enter, PhysicalKey.Enter, RawInputModifiers.Control);
        await UiTestHost.WaitForAsync(() => !flyout.IsOpen && !ReferenceEquals(original, grid.Source));
        Assert.True(button.IsFocused);
        Assert.Equal(1, publications);
        var current = runspace.GroupedResultsTreeSource!;
        Assert.Same(group, Assert.Single(current.Items));
        Assert.True(group.IsGroupExpanded);
        Assert.Same(selection, current.RowSelection!.SelectedItem);
        Assert.Same(raw, runspace.CurrentInspectorRawValue);
        Assert.Equal(names.Where(name => name is not ("StationOwner" or "CalibrationAge")), runspace.GetDisplayedGroupedResultColumns());
        Assert.Equal(new GridLength(197), Enumerable.Range(0, current.Columns.Count)
            .Select(index => current.Columns[index]).Single(column => Equals(column.Tag, "LatencyMs")).Width);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(shell.Window, "results-columns-applied-700.png", shell.ContentRoot)));

        Press(shell.Window, Key.Enter, PhysicalKey.Enter);
        await UiTestHost.WaitForAsync(() => filter.IsFocused);
        TopLevel.GetTopLevel(filter)!.KeyTextInput("no matching field");
        await UiTestHost.WaitForAsync(() => list.ItemCount == 0);
        Click(workspace.FindControl<Button>("ResultColumnChooserShowAll")!);
        Assert.Equal($"{names.Length} of {names.Length} shown", count.Text);
        Click(apply);
        await UiTestHost.WaitForAsync(() => !flyout.IsOpen && runspace.GetDisplayedGroupedResultColumns().SequenceEqual(names));
        Assert.Equal(2, publications);

        async Task HideAsync(string name, bool pointer)
        {
            Assert.True(filter.Focus());
            filter.SelectAll();
            var popup = TopLevel.GetTopLevel(filter)!;
            popup.KeyTextInput(name);
            await UiTestHost.WaitForAsync(() => list.ItemCount == 1 && list.SelectedItem is ResultColumnChoice { Shown: true } row &&
                row.Label == name && list.ContainerFromItem(row)?.Bounds.Height > 0);
            if (pointer)
            {
                Click(UiTestHost.FindRequiredDescendant<CheckBox>(list));
            }
            else
            {
                Press(popup, Key.Down, PhysicalKey.ArrowDown);
                Assert.True(list.IsKeyboardFocusWithin);
                Press(popup, Key.Space, PhysicalKey.Space);
            }
            Assert.False(Assert.IsType<ResultColumnChoice>(list.SelectedItem).Shown);
        }
    }

    [AvaloniaFact]
    public async Task HeaderMenuOpensTheChooserAndTheLastColumnCannotBeHidden()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var runspace = await PopulateAsync(shell);
        Assert.True(shell.ViewModel.ApplyGroupedResultColumnVisibility(runspace, new HashSet<string>(StringComparer.Ordinal) { "Temperature" }));
        var workspace = shell.Window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!;
        var grid = workspace.FindControl<TreeDataGrid>("ResultsTreeGrid")!;
        var filter = workspace.FindControl<TextBox>("ResultColumnChooserFilter")!;
        var list = workspace.FindControl<ListBox>("ResultColumnChooserList")!;
        var apply = workspace.FindControl<Button>("ResultColumnChooserApply")!;
        TreeDataGridColumnHeader? header = null;
        await UiTestHost.WaitForAsync(() => (header = grid.GetVisualDescendants().OfType<TreeDataGridColumnHeader>()
            .FirstOrDefault(item => Equals(item.Header, "Temperature") && item.Bounds.Width > 0)) is not null);
        Assert.True(header!.Focus());
        Press(shell.Window, Key.F10, PhysicalKey.F10, RawInputModifiers.Shift);
        await UiTestHost.WaitForAsync(() => grid.ContextMenu?.IsOpen == true);
        var menu = Assert.Single(grid.ContextMenu!.Items.OfType<MenuItem>(), item => Equals(item.Header, "Choose Columns..."));
        await UiTestHost.WaitForAsync(() => menu.Bounds.Height > 0);
        Click(menu);
        await UiTestHost.WaitForAsync(() => filter.IsFocused);
        var popup = TopLevel.GetTopLevel(filter)!;
        popup.KeyTextInput("Temperature");
        await UiTestHost.WaitForAsync(() => list.SelectedItem is ResultColumnChoice { Shown: true, CanToggle: false });
        Press(popup, Key.Down, PhysicalKey.ArrowDown);
        Press(popup, Key.Space, PhysicalKey.Space);
        Assert.True(Assert.IsType<ResultColumnChoice>(list.SelectedItem).Shown);
        Assert.False(apply.IsEnabled);
        Assert.Equal(["Temperature"], runspace.GetDisplayedGroupedResultColumns());
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EscapeOrAReplacementProjectionDropsStagedChanges(bool replaceProjection)
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var runspace = await PopulateAsync(shell);
        var workspace = shell.Window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!;
        var button = workspace.FindControl<Button>("ResultColumnChooserButton")!;
        var flyout = Assert.IsType<Flyout>(button.Flyout);
        var list = workspace.FindControl<ListBox>("ResultColumnChooserList")!;
        var filter = workspace.FindControl<TextBox>("ResultColumnChooserFilter")!;
        var apply = workspace.FindControl<Button>("ResultColumnChooserApply")!;
        var names = runspace.GetDisplayedGroupedResultColumns();
        Click(button);
        await UiTestHost.WaitForAsync(() => filter.IsFocused);
        var popup = TopLevel.GetTopLevel(filter)!;
        popup.KeyTextInput("StationOwner");
        await UiTestHost.WaitForAsync(() => list.ItemCount == 1);
        Press(popup, Key.Down, PhysicalKey.ArrowDown);
        Assert.True(list.IsKeyboardFocusWithin);
        Press(popup, Key.Space, PhysicalKey.Space);
        Assert.True(apply.IsEffectivelyEnabled);
        if (replaceProjection)
        {
            runspace.SelectedResultSortColumn = "LatencyMs";
        }
        else
        {
            // Key-down closes this popup; do not send key-up to a retired platform surface.
            popup.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        }
        await UiTestHost.WaitForAsync(() => !flyout.IsOpen);
        Assert.Equal(names, runspace.GetDisplayedGroupedResultColumns());
    }

    private static async Task<RunspaceTabViewModel> PopulateAsync(UiShellHandle shell)
    {
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.ResultsExplorer;
        runspace.CommandText = """
            foreach ($station in @('Harbor', 'Hilltop')) {
                [pscustomobject]@{
                    Station = $station; Sector = 'Coastal'; LatencyMs = 23; StationOwner = 'Operations'
                    CalibrationAge = 11; RetryCount = 2; Temperature = 18; Region = 'West'
                    PowerSource = 'Solar'; SampleRate = 60; Timestamp = '06:00'; ErrorCount = 0; Status = 'Ready'
                }
            }
            """;
        await shell.ViewModel.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.VisibleResultRows.Count == 2 &&
            runspace.GroupedResultsTreeSource?.Columns.Count >= 13);
        return runspace;
    }

    private static void Click(Control control, double? x = null)
    {
        var host = TopLevel.GetTopLevel(control)!;
        var point = control.TranslatePoint(new Point(x ?? control.Bounds.Width / 2, control.Bounds.Height / 2), host)!.Value;
        host.MouseDown(point, MouseButton.Left);
        host.MouseUp(point, MouseButton.Left);
    }

    private static void Press(TopLevel host, Key key, PhysicalKey physicalKey, RawInputModifiers mods = RawInputModifiers.None) =>
        host.KeyPress(key, mods, physicalKey, null);
}
