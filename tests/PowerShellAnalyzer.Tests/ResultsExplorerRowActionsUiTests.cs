using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.Tests;

public sealed class ResultsExplorerRowActionsUiTests
{
    [AvaloniaFact]
    public async Task PointerAndKeyboardActOnTheExactRowAndDrillIntoNestedCollections()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        var clipboard = window.Clipboard!;
        var runspace = shell.ViewModel.SelectedRunspace!;
        var workspace = window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!;
        var grouped = workspace.FindControl<TreeDataGrid>("ResultsTreeGrid")!;
        var hierarchical = workspace.FindControl<TreeDataGrid>("HierarchicalResultsTreeGrid")!;
        var mode = workspace.FindControl<ToggleButton>("ResultHierarchicalToggle")!;
        runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.ResultsExplorer;
        runspace.CommandText = """
            $row = [pscustomobject]@{
                Meta = [ordered]@{ Members = @('db', 'api'); Flags = @{ Ready = $true } }
                Name = 'zulu'
                Note = "line one`tline `"two`""
            }
            $row
            [pscustomobject]@{ Meta = @{}; Name = 'alpha'; Note = 'other' }
            $row
            """;
        await shell.ViewModel.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.VisibleResultRows.Count == 3);
        runspace.SelectedResultSortColumn = "Name";
        var group = await FindRowAsync(grouped, model => model is ResultTreeNodeViewModel { IsGroup: true });
        var groupModel = Assert.IsType<ResultTreeNodeViewModel>(group.Model);
        Click(window, group.TryGetCell(0)!);
        Press(window, Key.C, PhysicalKey.C, RawInputModifiers.Control | RawInputModifiers.Shift);
        Assert.Equal(groupModel.Label, await clipboard.TryGetTextAsync());
        Click(window, group.TryGetCell(1)!);
        Press(window, Key.C, PhysicalKey.C, RawInputModifiers.Control | RawInputModifiers.Shift);
        Assert.Equal(groupModel.Label, await clipboard.TryGetTextAsync());
        Click(window, group, MouseButton.Right);
        await ClickMenuItemAsync(group, "Expand Group");

        var first = await FindRowAsync(grouped, model => model is ResultTreeNodeViewModel { Row.OutputIndex: 1 });
        Click(window, first);
        await UiTestHost.WaitForAsync(() => first.IsSelected);
        Press(window, Key.C, PhysicalKey.C, RawInputModifiers.Control);
        Assert.Contains("\talpha\tother", await clipboard.TryGetTextAsync());

        var duplicate = await FindRowAsync(grouped, model => model is ResultTreeNodeViewModel { Row.OutputIndex: 2 });
        Click(window, duplicate, MouseButton.Right);
        await ClickMenuItemAsync(duplicate, "Copy Row");
        Assert.Contains("\tzulu\t\"line one\tline \"\"two\"\"\"", await clipboard.TryGetTextAsync());
        Assert.Equal(2, runspace.SelectedResultRow?.OutputIndex);

        Click(window, duplicate, MouseButton.Right);
        await ClickMenuItemAsync(duplicate, "Open in Hierarchy");
        var root = await FindRowAsync(hierarchical, model => model is HierarchicalResultNodeViewModel { Name: "2" });
        await UiTestHost.WaitForAsync(() => root.IsSelected && root.IsKeyboardFocusWithin && mode.IsChecked == true);
        await WaitForInspectedNameAsync(2, "zulu");
        Assert.Equal(2, runspace.GroupedResultsTreeSource!.RowSelection!.SelectedItem!.Row!.OutputIndex);

        Press(window, Key.Down, PhysicalKey.ArrowDown);
        var meta = await FindRowAsync(hierarchical, model => model is HierarchicalResultNodeViewModel { Name: "Meta" });
        await UiTestHost.WaitForAsync(() => meta.IsSelected && meta.IsKeyboardFocusWithin);
        Press(window, Key.F10, PhysicalKey.F10, RawInputModifiers.Shift);
        await UiTestHost.WaitForAsync(() => meta.ContextMenu?.IsOpen == true);
        var menu = meta.ContextMenu!;
        var popup = Assert.IsAssignableFrom<TopLevel>(TopLevel.GetTopLevel(menu));
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(popup, "results-row-context-menu.png", shell.ContentRoot)));
        Press(popup, Key.Down, PhysicalKey.ArrowDown);
        Press(popup, Key.Enter, PhysicalKey.Enter);
        await UiTestHost.WaitForAsync(() => !menu.IsOpen);
        Assert.Matches(@"^Meta\tOrderedDictionary\t\[2 items\]$", await clipboard.TryGetTextAsync());

        Press(window, Key.Enter, PhysicalKey.Enter);
        var members = await FindRowAsync(hierarchical, model => model is HierarchicalResultNodeViewModel { Name: "Members", Contents: "[2 items]" });
        Click(window, members, MouseButton.Right);
        await ClickMenuItemAsync(members, "Expand Value");
        var api = await FindRowAsync(hierarchical, model => model is HierarchicalResultNodeViewModel { Name: "1", Contents: "api" });
        Click(window, api);
        Press(window, Key.C, PhysicalKey.C, RawInputModifiers.Meta);
        Assert.Equal("1\tString\tapi", await clipboard.TryGetTextAsync());
        var flags = await FindRowAsync(hierarchical, model => model is HierarchicalResultNodeViewModel { Name: "Flags", Contents: "[1 item]" });
        Click(window, flags);
        Press(window, Key.Enter, PhysicalKey.Enter);
        await FindRowAsync(hierarchical, model => model is HierarchicalResultNodeViewModel { Name: "Ready", Contents: "True" });
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "results-actions-hierarchy.png", shell.ContentRoot)));

        Click(window, mode);
        await UiTestHost.WaitForAsync(() => grouped.IsEffectivelyVisible);
        duplicate = await FindRowAsync(grouped, model => model is ResultTreeNodeViewModel { Row.OutputIndex: 2 });
        Assert.True(duplicate.IsSelected);
        first = await FindRowAsync(grouped, model => model is ResultTreeNodeViewModel { Row.OutputIndex: 1 });
        Click(window, first);
        Press(window, Key.Enter, PhysicalKey.Enter);
        await UiTestHost.WaitForAsync(() => runspace.SelectedHierarchicalResultNode?.Name == "1");
        await WaitForInspectedNameAsync(1, "alpha");

        Task WaitForInspectedNameAsync(int index, string name) => UiTestHost.WaitForAsync(() =>
            ReferenceEquals(runspace.ResultRows[index], runspace.CurrentInspectorRawValue) &&
            runspace.InspectorEntries.Any(entry => entry.Name == "Name" && entry.DisplayValue == name));
    }

    [AvaloniaFact]
    public async Task CopyCellUsesTheFocusedOrPointedCapturedColumnAndRetiresOnRebuild()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        window.Width = 1240;
        window.Height = 780;
        var vm = shell.ViewModel;
        var runspace = Assert.Single(vm.Runspaces);
        var workspace = window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!;
        var grid = workspace.FindControl<TreeDataGrid>("ResultsTreeGrid")!;
        var clipboard = window.Clipboard!;
        const string value = "line one\tline \"two\"\nnext";
        runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.ResultsExplorer;
        runspace.CommandText = """
            [pscustomobject]@{ Name = 'Zulu'; Type = 'station'; Note = "line one`tline `"two`"`nnext" }
            [pscustomobject]@{ Name = 'Alpha'; Type = 'sensor'; Note = 'another cell' }
            """;
        await vm.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.VisibleResultRows.Count == 2);
        runspace.SelectedResultGrouping = RunspaceTabViewModel.NoResultGrouping;
        var first = await FindRowAsync(grid, model => model is ResultTreeNodeViewModel { Row.OutputIndex: 0 });
        var source = runspace.GroupedResultsTreeSource!;
        var noteIndex = Enumerable.Range(0, source.Columns.Count).Single(index => Equals(source.Columns[index].Tag, "Note"));
        await UiTestHost.WaitForAsync(() => first.TryGetCell(noteIndex) is { Bounds.Width: > 0 } &&
            first.TryGetCell(noteIndex - 1) is { Bounds.Width: > 0 });
        var cell = Assert.IsAssignableFrom<TreeDataGridCell>(first.TryGetCell(noteIndex));
        Click(window, first.TryGetCell(noteIndex - 1)!);
        Press(window, Key.Tab, PhysicalKey.Tab);
        await UiTestHost.WaitForAsync(() => cell.IsKeyboardFocusWithin);
        source.RowSelection!.SelectedIndex = new IndexPath(1);
        await UiTestHost.WaitForAsync(() => runspace.SelectedResultRow?.OutputIndex == 1 &&
            ReferenceEquals(runspace.CurrentInspectorRawValue, runspace.ResultRows[1]));
        await clipboard.SetTextAsync("before cell copy");

        Press(window, Key.C, PhysicalKey.C, RawInputModifiers.Control | RawInputModifiers.Shift);
        Assert.Equal(value, await clipboard.TryGetTextAsync());
        Assert.Equal(1, runspace.SelectedResultRow?.OutputIndex);
        Assert.True(cell.IsKeyboardFocusWithin);
        Press(window, Key.C, PhysicalKey.C, RawInputModifiers.Control);
        Assert.EndsWith("\t\"line one\tline \"\"two\"\"\nnext\"", await clipboard.TryGetTextAsync(), StringComparison.Ordinal);

        Click(window, cell, MouseButton.Right);
        await UiTestHost.WaitForAsync(() => first.ContextMenu?.IsOpen == true);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "results-copy-cell-menu.png", shell.ContentRoot)));
        await ClickMenuItemAsync(first, "Copy Cell");
        Assert.Equal(value, await clipboard.TryGetTextAsync());

        Click(window, cell, MouseButton.Right);
        await UiTestHost.WaitForAsync(() => first.ContextMenu?.IsOpen == true);
        var retiredMenu = first.ContextMenu!;
        var retiredCopy = Assert.Single(retiredMenu.Items.OfType<MenuItem>(), item => Equals(item.Header, "Copy Cell"));
        var retiredRowCopy = Assert.Single(retiredMenu.Items.OfType<MenuItem>(), item => Equals(item.Header, "Copy Row"));
        runspace.SelectedResultSortColumn = "Name";
        await UiTestHost.WaitForAsync(() => !ReferenceEquals(grid.Source, source) && !retiredMenu.IsOpen);
        await clipboard.SetTextAsync("before retired copy");
        retiredCopy.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        retiredRowCopy.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Assert.Equal("before retired copy", await clipboard.TryGetTextAsync());
    }

    [AvaloniaFact]
    public async Task CopyUsesTheFocusedRowAndDoesNotFallBackToASelectionFromOutsideTheGrid()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        var clipboard = window.Clipboard!;
        var runspace = shell.ViewModel.SelectedRunspace!;
        var workspace = window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!;
        var grid = workspace.FindControl<TreeDataGrid>("ResultsTreeGrid")!;
        runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.ResultsExplorer;
        runspace.CommandText = "'first'; 'second'";
        await shell.ViewModel.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.VisibleResultRows.Count == 2);
        runspace.SelectedResultGrouping = RunspaceTabViewModel.NoResultGrouping;
        var first = await FindRowAsync(grid, model => model is ResultTreeNodeViewModel { Row.OutputIndex: 0 });
        var second = await FindRowAsync(grid, model => model is ResultTreeNodeViewModel { Row.OutputIndex: 1 });
        Click(window, first);
        await UiTestHost.WaitForAsync(() => first.IsSelected && first.IsKeyboardFocusWithin);
        runspace.GroupedResultsTreeSource!.RowSelection!.SelectedIndex = new IndexPath(1);
        await UiTestHost.WaitForAsync(() => second.IsSelected && first.IsKeyboardFocusWithin);

        Press(window, Key.C, PhysicalKey.C, RawInputModifiers.Control);
        Assert.Equal("String\tfirst", await clipboard.TryGetTextAsync());
        Assert.True(second.IsSelected);
        var header = UiTestHost.FindRequiredDescendant<TreeDataGridColumnHeader>(grid);
        Click(window, header, MouseButton.Right);
        await UiTestHost.WaitForAsync(() => grid.ContextMenu?.IsOpen == true);
        Assert.Null(first.ContextMenu);
        Assert.Null(second.ContextMenu);
        grid.ContextMenu!.Close();
        await UiTestHost.WaitForAsync(() => grid.ContextMenu is null);
        Click(window, first);
        runspace.GroupedResultsTreeSource.RowSelection.SelectedIndex = new IndexPath(1);
        Press(window, Key.F10, PhysicalKey.F10, RawInputModifiers.Shift);
        await UiTestHost.WaitForAsync(() => first.ContextMenu?.IsOpen == true);
        await ClickMenuItemAsync(first, "Open in Hierarchy");
        await UiTestHost.WaitForAsync(() => runspace.SelectedHierarchicalResultNode?.Name == "0");
        Assert.Equal(1, runspace.GroupedResultsTreeSource.RowSelection.SelectedItem!.Row!.OutputIndex);

        var command = workspace.FindControl<TextBox>("CommandBox")!;
        Click(window, command);
        Press(window, Key.C, PhysicalKey.C, RawInputModifiers.Control);
        Assert.Equal("String\tfirst", await clipboard.TryGetTextAsync());
    }

    [AvaloniaFact]
    public async Task ReturningByKeyboardRevealsTheExactSelectedOccurrenceAfterSort()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        window.Width = 800;
        var runspace = shell.ViewModel.SelectedRunspace!;
        var workspace = window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!;
        var grid = workspace.FindControl<TreeDataGrid>("ResultsTreeGrid")!;
        var command = workspace.FindControl<TextBox>("CommandBox")!;
        var clipboard = window.Clipboard!;
        runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.ResultsExplorer;
        runspace.CommandText = "1..180 | ForEach-Object { [pscustomobject]@{ Name = 'Record {0:D3}' -f $_; Ordinal = $_ } }";
        await shell.ViewModel.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.VisibleResultRows.Count == 180);
        runspace.SelectedResultGrouping = RunspaceTabViewModel.NoResultGrouping;
        runspace.SelectedResultSortColumn = "Name";
        var row = await FindRowAsync(grid, IsFirstOccurrence);
        Click(window, row);
        await UiTestHost.WaitForAsync(() => row.IsSelected && runspace.SelectedResultRow?.OutputIndex == 0);
        Assert.True(command.Focus());

        runspace.IsResultSortDescending = true;
        await UiTestHost.WaitForAsync(() => ModelRowIndex() == 179 && grid.TryGetRow(179) is null);
        Assert.True(command.IsFocused);
        Assert.Equal(0, runspace.SelectedResultRow?.OutputIndex);

        // A queued reveal cannot move focus back from the Command box.
        Assert.True(grid.Focus(NavigationMethod.Tab));
        Assert.True(command.Focus());
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
        Assert.True(command.IsFocused);
        Assert.Null(grid.TryGetRow(179));

        Assert.True(workspace.FindControl<ToggleButton>("TraceResultsToggle")!.Focus());
        Press(window, Key.Tab, PhysicalKey.Tab);
        row = await FindRowAsync(grid, IsFirstOccurrence);
        await UiTestHost.WaitForAsync(() => row.IsSelected && row.IsKeyboardFocusWithin);
        var point = row.TranslatePoint(default, grid)!.Value;
        Assert.InRange(point.Y, 0, grid.Bounds.Height - row.Bounds.Height);
        Assert.Equal(0, runspace.SelectedResultRow?.OutputIndex);
        Assert.Same(runspace.ResultRows[0], runspace.CurrentInspectorRawValue);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "results-keyboard-reveal-800.png", shell.ContentRoot)));

        Press(window, Key.C, PhysicalKey.C, RawInputModifiers.Control);
        var copied = await clipboard.TryGetTextAsync();
        Assert.EndsWith("\tRecord 001\t1", copied, StringComparison.Ordinal);
        Press(window, Key.F10, PhysicalKey.F10, RawInputModifiers.Shift);
        await ClickMenuItemAsync(row, "Copy Row");
        Assert.Equal(copied, await clipboard.TryGetTextAsync());

        int ModelRowIndex() => grid.Rows is { } rows && grid.RowSelection is { } selection
            ? rows.ModelIndexToRowIndex(selection.SelectedIndex)
            : -1;

        static bool IsFirstOccurrence(object? model) => model is ResultTreeNodeViewModel { Row.OutputIndex: 0 };
    }

    private static async Task<TreeDataGridRow> FindRowAsync(TreeDataGrid grid, Func<object?, bool> match)
    {
        TreeDataGridRow? row = null;
        await UiTestHost.WaitForAsync(() => (row = grid.GetVisualDescendants().OfType<TreeDataGridRow>()
            .FirstOrDefault(item => item.IsEffectivelyVisible && item.Bounds.Height > 0 && match(item.Model))) is not null);
        return row!;
    }

    private static async Task ClickMenuItemAsync(TreeDataGridRow row, string label)
    {
        await UiTestHost.WaitForAsync(() => row.ContextMenu?.IsOpen == true);
        var menu = row.ContextMenu!;
        var item = Assert.Single(menu.Items.OfType<MenuItem>(), item => Equals(item.Header, label));
        await UiTestHost.WaitForAsync(() => item.Bounds.Height > 0 && item.IsEffectivelyVisible);
        Click(Assert.IsAssignableFrom<TopLevel>(TopLevel.GetTopLevel(item)), item);
        await UiTestHost.WaitForAsync(() => !menu.IsOpen);
    }

    private static void Click(TopLevel topLevel, Control control, MouseButton button = MouseButton.Left)
    {
        var point = control.TranslatePoint(new Point(Math.Min(60, control.Bounds.Width / 2), control.Bounds.Height / 2), topLevel)!.Value;
        topLevel.MouseDown(point, button);
        topLevel.MouseUp(point, button);
    }

    private static void Press(TopLevel topLevel, Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        topLevel.KeyPress(key, modifiers, physical, null);
        topLevel.KeyRelease(key, modifiers, physical, null);
    }
}
