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
        var mode = workspace.FindControl<ToggleSwitch>("ResultHierarchicalToggle")!;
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
        Assert.Null(first.ContextMenu);
        Assert.Null(second.ContextMenu);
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
