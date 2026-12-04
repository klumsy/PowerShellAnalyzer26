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

public sealed class ResultsColumnChooserUiTests
{
    [AvaloniaTheory]
    [InlineData(700)]
    [InlineData(1180)]
    public async Task JumpRevealsAndFocusesTheFarColumnOfTheSameCapturedRow(int width)
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        window.Width = width;
        window.Height = 700;
        var runspace = await PopulateAsync(shell);
        var workspace = window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!;
        var grid = workspace.FindControl<TreeDataGrid>("ResultsTreeGrid")!;
        var source = runspace.GroupedResultsTreeSource!;
        var history = runspace.ResultHistory;
        var execution = runspace.LatestExecutionRequestId;
        var group = Assert.Single(source.Items);
        source.Expand(new IndexPath(0));
        var rowPath = new IndexPath(0, 1);
        source.RowSelection!.SelectedIndex = rowPath;
        var row = source.RowSelection.SelectedItem!;
        var captured = row.Row!;
        var rowIndex = source.Rows.ModelIndexToRowIndex(rowPath);
        await UiTestHost.WaitForAsync(() => grid.TryGetCell(0, rowIndex) is { Bounds.Width: > 0 } &&
            runspace.SelectedResultRow?.OutputIndex == captured.OutputIndex);
        var origin = grid.TryGetCell(0, rowIndex)!;
        Assert.True(origin.Focus());
        var inspector = runspace.CurrentInspectorRawValue;
        var scroll = Assert.IsType<ScrollViewer>(grid.Scroll);
        var last = source.Columns.Count - 1;
        var key = Assert.IsType<string>(source.Columns[last].Tag);
        var label = Assert.IsType<string>(source.Columns[last].Header);
        Assert.True(scroll.Offset.X < 1 && scroll.Extent.Width > scroll.Viewport.Width + 100);

        var button = workspace.FindControl<Button>("ResultColumnChooserButton")!;
        var flyout = Assert.IsType<Flyout>(button.Flyout);
        Assert.True(flyout.Popup.ShouldUseOverlayLayer);
        var filter = workspace.FindControl<TextBox>("ResultColumnChooserFilter")!;
        var list = workspace.FindControl<ListBox>("ResultColumnChooserList")!;
        var go = workspace.FindControl<Button>("ResultColumnChooserJump");
        Assert.NotNull(go);
        Press(window, Key.G, PhysicalKey.G, RawInputModifiers.Control);
        await UiTestHost.WaitForAsync(() => filter.IsFocused);
        var popup = TopLevel.GetTopLevel(filter)!;
        popup.KeyTextInput(label);
        await UiTestHost.WaitForAsync(() => list.SelectedItem is ResultColumnChoice choice && choice.Key == key && go.IsEnabled);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, $"results-find-column-{width}.png", shell.ContentRoot)));
        Press(popup, Key.Enter, PhysicalKey.Enter);
        await UiTestHost.WaitForAsync(() => !flyout.IsOpen && grid.TryGetCell(last, rowIndex) is { IsFocused: true });
        var target = grid.TryGetCell(last, rowIndex)!;
        var viewport = target.FindAncestorOfType<ScrollContentPresenter>()!;
        var left = target.TranslatePoint(default, viewport)!.Value.X;
        Assert.InRange(left, -1, viewport.Bounds.Width - target.Bounds.Width + 1);
        Assert.True(scroll.Offset.X > 100);
        Assert.Same(source, grid.Source);
        Assert.Same(row, source.RowSelection.SelectedItem);
        Assert.Same(inspector, runspace.CurrentInspectorRawValue);
        Assert.Same(history, runspace.ResultHistory);
        Assert.Equal(execution, runspace.LatestExecutionRequestId);
        Press(window, Key.C, PhysicalKey.C, RawInputModifiers.Control | RawInputModifiers.Shift);
        Assert.Equal(captured[key], await window.Clipboard!.TryGetTextAsync());
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, $"results-revealed-column-{width}.png", shell.ContentRoot)));

        Press(window, Key.G, PhysicalKey.G, RawInputModifiers.Control);
        await UiTestHost.WaitForAsync(() => filter.IsFocused);
        popup = TopLevel.GetTopLevel(filter)!;
        popup.KeyTextInput("LatencyMs");
        await UiTestHost.WaitForAsync(() => list.SelectedItem is ResultColumnChoice { Key: "LatencyMs" } && go.IsEnabled);
        Press(popup, Key.Down, PhysicalKey.ArrowDown);
        Press(popup, Key.Space, PhysicalKey.Space);
        Assert.False(go.IsEnabled);
        Press(popup, Key.Enter, PhysicalKey.Enter);
        Assert.True(flyout.IsOpen);
        Press(popup, Key.Escape, PhysicalKey.Escape);
        await UiTestHost.WaitForAsync(() => !flyout.IsOpen && target.IsFocused);
        Assert.Contains("LatencyMs", runspace.GetDisplayedGroupedResultColumns());
    }

    [AvaloniaTheory]
    [InlineData("none")]
    [InlineData("visibility")]
    [InlineData("tab round trip")]
    public async Task HeaderJumpDoesNotExpandAGroupOrFollowAReplacementProjection(string change)
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        window.Width = window.MinWidth;
        var runspace = await PopulateAsync(shell);
        var workspace = window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!;
        var grid = workspace.FindControl<TreeDataGrid>("ResultsTreeGrid")!;
        var source = runspace.GroupedResultsTreeSource!;
        var group = Assert.Single(source.Items);
        var selected = source.RowSelection!.SelectedItem;
        var index = source.Columns.Count - 1;
        var name = Assert.IsType<string>(source.Columns[index].Header);
        await UiTestHost.WaitForAsync(() => grid.ColumnHeadersPresenter?.TryGetElement(0) is { Bounds.Width: > 0 });
        Assert.True(grid.ColumnHeadersPresenter!.TryGetElement(0)!.Focus());
        Press(window, Key.G, PhysicalKey.G, RawInputModifiers.Control);
        var filter = workspace.FindControl<TextBox>("ResultColumnChooserFilter")!;
        await UiTestHost.WaitForAsync(() => filter.IsFocused);
        var popup = TopLevel.GetTopLevel(filter)!;
        popup.KeyTextInput(name);
        var go = workspace.FindControl<Button>("ResultColumnChooserJump")!;
        await UiTestHost.WaitForAsync(() => go.IsEffectivelyEnabled);
        if (change != "none")
        {
            var flyout = workspace.FindControl<Button>("ResultColumnChooserButton")!.Flyout!;
            flyout.Closed += (_, _) =>
            {
                if (change == "tab round trip")
                {
                    runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.Console;
                    runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.ResultsExplorer;
                    return;
                }
                var shown = runspace.GetDisplayedGroupedResultColumns().Where(column => column != "LatencyMs")
                    .ToHashSet(StringComparer.Ordinal);
                Assert.True(shell.ViewModel.ApplyGroupedResultColumnVisibility(runspace, shown));
            };
        }
        Press(popup, Key.Enter, PhysicalKey.Enter);
        if (change != "none")
        {
            if (change == "visibility") await UiTestHost.WaitForAsync(() => !ReferenceEquals(grid.Source, source));
            await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(static () => { }, Avalonia.Threading.DispatcherPriority.Background);
            Assert.NotEqual($"Showing column {name}.", shell.ViewModel.StatusText);
            Assert.False(grid.GetVisualDescendants().OfType<TreeDataGridColumnHeader>()
                .Any(header => header.IsFocused && Equals(header.Header, name)));
        }
        else
        {
            await UiTestHost.WaitForAsync(() => grid.ColumnHeadersPresenter?.TryGetElement(index) is { IsFocused: true });
            Assert.Same(source, grid.Source);
            Assert.Same(selected, source.RowSelection.SelectedItem);
        }
        Assert.False(group.IsGroupExpanded);
    }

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
        var go = workspace.FindControl<Button>("ResultColumnChooserJump")!;
        TreeDataGridColumnHeader? header = null;
        await UiTestHost.WaitForAsync(() => (header = grid.GetVisualDescendants().OfType<TreeDataGridColumnHeader>()
            .FirstOrDefault(item => Equals(item.Header, "Temperature") && item.Bounds.Width > 0)) is not null);
        Assert.True(header!.Focus());
        Press(shell.Window, Key.F10, PhysicalKey.F10, RawInputModifiers.Shift);
        shell.Window.KeyRelease(Key.F10, RawInputModifiers.None, PhysicalKey.F10, null);
        await UiTestHost.WaitForAsync(() => grid.ContextMenu?.IsOpen == true);
        var menu = Assert.Single(grid.ContextMenu!.Items.OfType<MenuItem>(), item => Equals(item.Header, "Choose Columns..."));
        await UiTestHost.WaitForAsync(() => menu.Bounds.Height > 0);
        Click(menu);
        await UiTestHost.WaitForAsync(() => filter.IsFocused);
        var popup = TopLevel.GetTopLevel(filter)!;
        popup.KeyTextInput("StationOwner");
        await UiTestHost.WaitForAsync(() => list.SelectedItem is ResultColumnChoice { Shown: false, Key: "StationOwner" });
        Assert.False(go.IsEnabled);
        Press(popup, Key.Enter, PhysicalKey.Enter);
        Assert.True(grid.IsEffectivelyVisible);
        Assert.True(filter.IsFocused);
        filter.SelectAll();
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
