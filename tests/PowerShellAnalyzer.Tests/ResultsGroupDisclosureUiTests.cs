using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Raw;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.Tests;

public sealed class ResultsGroupDisclosureUiTests
{
    [AvaloniaFact]
    public async Task BatchDisclosureKeepsTheCapturedGridAndInspectorAndScopesToOneBranch()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        window.Width = window.MinWidth;
        window.Height = 760;
        var vm = shell.ViewModel;
        var runspace = vm.SelectedRunspace!;
        var view = window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!;
        var grid = view.FindControl<TreeDataGrid>("ResultsTreeGrid")!;
        var keys = view.FindControl<Button>("ResultGroupKeysButton")!;
        var flyout = Assert.IsType<Flyout>(keys.Flyout);
        var controls = Assert.IsType<StackPanel>(flyout.Content);
        var keyList = UiTestHost.FindRequiredDescendant<ListBox>(controls, "ResultGroupKeyList");
        var expand = UiTestHost.FindRequiredDescendant<Button>(controls, "ResultExpandAllGroups");
        var collapse = UiTestHost.FindRequiredDescendant<Button>(controls, "ResultCollapseAllGroups");

        await PopulateAsync(runspace);
        var source = runspace.GroupedResultsTreeSource!;
        var roots = source.Items.ToArray();
        var (north, south) = (roots[0], roots[1]);
        var ready = north.Children.Single(node => node.GroupKey == "Ready");
        var leaf = Assert.Single(ready.Children);
        Assert.Equal(2, source.Rows.Count);

        await OpenGroupKeysAsync();
        Assert.True(expand.IsEnabled);
        Assert.False(collapse.IsEnabled);
        await ActivateAsync(expand);
        Assert.Equal(10, source.Rows.Count);
        Assert.Same(source, runspace.GroupedResultsTreeSource);

        var leafRow = await FindRowAsync(leaf);
        Click(leafRow.TryGetCell(0)!);
        await UiTestHost.WaitForAsync(() => ReferenceEquals(leaf.Row!.Source, runspace.CurrentInspectorRawValue));
        var inspector = runspace.SelectedInspectorTarget;
        var southRow = await FindRowAsync(south);
        Click(southRow.TryGetCell(0)!, MouseButton.Right);
        await ChooseBranchItemAsync(southRow, "Collapse group and subgroups");
        Assert.True(north.IsGroupExpanded);
        Assert.False(south.IsGroupExpanded);
        Assert.Same(inspector, runspace.SelectedInspectorTarget);
        var readyPath = new IndexPath(0, north.Children.ToList().IndexOf(ready));
        source.Collapse(readyPath);
        southRow = await FindRowAsync(south);
        Click(southRow.TryGetCell(0)!);
        Press(window, Key.F10, PhysicalKey.F10, RawInputModifiers.Shift);
        await ChooseBranchItemAsync(southRow, "Expand group and subgroups");
        Assert.Equal(9, source.Rows.Count);
        Assert.True(south.IsGroupExpanded);
        Assert.False(ready.IsGroupExpanded);
        await UiTestHost.WaitForAsync(() => grid.IsKeyboardFocusWithin);
        source.Expand(readyPath);

        leafRow = await FindRowAsync(leaf);
        Click(leafRow.TryGetCell(0)!);
        Assert.Same(leaf, source.RowSelection!.SelectedItem);
        source.Collapse(new IndexPath(1));
        Assert.All(south.Children, node => Assert.True(node.IsGroupExpanded));
        await OpenGroupKeysAsync();
        Assert.True(expand.IsEnabled);
        Assert.True(collapse.IsEnabled);
        var popup = Assert.IsAssignableFrom<TopLevel>(TopLevel.GetTopLevel(controls));
        var left = new Rect(expand.TranslatePoint(default, popup)!.Value, expand.Bounds.Size);
        var right = new Rect(collapse.TranslatePoint(default, popup)!.Value, collapse.Bounds.Size);
        Assert.False(left.Intersects(right));
        Assert.True(new Rect(popup.ClientSize).Inflate(1).Contains(left.Union(right)));
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(popup, "results-group-disclosure-menu-700.png", shell.ContentRoot)));
        await ActivateAsync(collapse);
        Assert.Equal(2, source.Rows.Count);
        Assert.Same(north, source.RowSelection.SelectedItem);
        Assert.Null(runspace.SelectedResultRow);
        Assert.Same(inspector, runspace.SelectedInspectorTarget);
        Assert.Same(leaf.Row!.Source, runspace.CurrentInspectorRawValue);

        // A previously expanded but now hidden subgroup must not reopen after a plain root toggle.
        source.Expand(new IndexPath(1));
        Assert.Equal(4, source.Rows.Count);
        Assert.All(south.Children, node => Assert.False(node.IsGroupExpanded));
        source.Expand(new IndexPath(0));
        Assert.Equal(6, source.Rows.Count);
        Assert.All(north.Children, node => Assert.False(node.IsGroupExpanded));
        await OpenGroupKeysAsync();
        await ActivateAsync(expand);
        Assert.Equal(10, source.Rows.Count);
        await OpenGroupKeysAsync();
        Assert.False(expand.IsEnabled);
        Press(Assert.IsAssignableFrom<TopLevel>(TopLevel.GetTopLevel(controls)), Key.Escape, PhysicalKey.Escape);
        await UiTestHost.WaitForAsync(() => !flyout.IsOpen);
        vm.ToggleFileExplorerCommand.Execute(null);
        window.Height = 900;
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "results-group-disclosure-expanded-700.png", shell.ContentRoot)));

        await OpenGroupKeysAsync();
        await vm.NewRunspaceCommand.ExecuteAsync(null);
        var other = vm.SelectedRunspace!;
        await PopulateAsync(other);
        Assert.False(flyout.IsOpen);
        collapse.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(2, other.GroupedResultsTreeSource!.Rows.Count);
        Assert.Equal(10, source.Rows.Count);
        other.SelectedResultGrouping = RunspaceTabViewModel.NoResultGrouping;
        await OpenGroupKeysAsync(hasKey: false);
        Assert.False(expand.IsEnabled);
        Assert.False(collapse.IsEnabled);

        async Task PopulateAsync(RunspaceTabViewModel owner)
        {
            owner.SelectedWorkspaceTab = RunspaceWorkspaceTab.ResultsExplorer;
            owner.CommandText = """
                [pscustomobject]@{Sector='North'; State='Ready'; Signal=86}
                [pscustomobject]@{Sector='North'; State='Hold'; Signal=25}
                [pscustomobject]@{Sector='South'; State='Hold'; Signal=41}
                [pscustomobject]@{Sector='South'; State='Ready'; Signal=92}
                """;
            await vm.RunCommandCommand.ExecuteAsync(null);
            await UiTestHost.WaitForAsync(() => !owner.IsBusy && owner.VisibleResultRows.Count == 4);
            owner.SetResultGroupingKeys(["Sector", "State"]);
            await UiTestHost.WaitForAsync(() => ReferenceEquals(grid.Source, owner.GroupedResultsTreeSource) && grid.IsEffectivelyVisible);
        }

        async Task OpenGroupKeysAsync(bool hasKey = true)
        {
            Assert.True(keys.Focus());
            Press(window, Key.Space, PhysicalKey.Space);
            await UiTestHost.WaitForAsync(() => flyout.IsOpen && (!hasKey || keyList.IsKeyboardFocusWithin));
        }

        async Task ActivateAsync(Button target)
        {
            var popup = Assert.IsAssignableFrom<TopLevel>(TopLevel.GetTopLevel(controls));
            for (var i = 0; i < 12 && !target.IsFocused; i++)
            {
                Press(popup, Key.Tab, PhysicalKey.Tab);
            }
            Assert.True(target.IsFocused);
            Press(popup, Key.Space, PhysicalKey.Space);
            await UiTestHost.WaitForAsync(() => !flyout.IsOpen && keys.IsFocused);
        }

        async Task<TreeDataGridRow> FindRowAsync(ResultTreeNodeViewModel node)
        {
            var rowIndex = Enumerable.Range(0, source.Rows.Count).Single(index => ReferenceEquals(source.Rows[index].Model, node));
            await UiTestHost.WaitForAsync(() => grid.RowsPresenter is not null);
            var row = Assert.IsType<TreeDataGridRow>(grid.RowsPresenter!.BringIntoView(rowIndex));
            await UiTestHost.WaitForAsync(() => row.IsEffectivelyVisible && ReferenceEquals(row.Model, node) &&
                row.TryGetCell(0) is { Bounds.Width: > 0 });
            return row;
        }

        static async Task ChooseBranchItemAsync(TreeDataGridRow row, string label)
        {
            await UiTestHost.WaitForAsync(() => row.ContextMenu?.IsOpen == true);
            var menu = row.ContextMenu!;
            var item = menu.Items.OfType<MenuItem>().Single(item => Equals(item.Header, label));
            Assert.True(item.Focus());
            Press(Assert.IsAssignableFrom<TopLevel>(TopLevel.GetTopLevel(menu)), Key.Enter, PhysicalKey.Enter);
            await UiTestHost.WaitForAsync(() => !menu.IsOpen);
        }

        void Click(Control control, MouseButton button = MouseButton.Left)
        {
            var point = control.TranslatePoint(new Point(Math.Min(60, control.Bounds.Width / 2), control.Bounds.Height / 2), window)!.Value;
            window.MouseDown(point, button);
            window.MouseUp(point, button);
        }
    }

    private static void Press(TopLevel top, Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        top.KeyPress(key, modifiers, physical, null);
        top.KeyRelease(key, modifiers, physical, null);
    }
}
