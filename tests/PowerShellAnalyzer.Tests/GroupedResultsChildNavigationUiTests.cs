using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Threading;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.Tests;

public sealed class GroupedResultsChildNavigationUiTests
{
    private const int GroupIndex = 30;
    private static readonly IndexPath GroupPath = new(GroupIndex);
    private static readonly IndexPath FirstChild = new(GroupIndex, 0);
    private static readonly IndexPath SecondChild = new(GroupIndex, 1);

    [AvaloniaFact]
    public async Task RightRightEnterOpensTheExactChildWithoutASecondClick()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (runspace, grid, _, hierarchy) = await PopulateAsync(shell);
        var source = runspace.GroupedResultsTreeSource!;
        Assert.True(source.TryGetModelAt(FirstChild, out var expected));
        var occurrence = Assert.IsType<ResultTreeNodeViewModel>(expected).Row!.OutputIndex;
        Assert.True(runspace.HierarchicalResultsTreeSource!.TryGetModelAt(new IndexPath(occurrence), out var expectedRoot));

        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            ExpandFocusedGroup(shell.Window, grid);
            var childIndex = source.Rows.ModelIndexToRowIndex(FirstChild);
            Assert.Null(grid.TryGetRow(childIndex));

            Press(shell.Window, Key.Right, PhysicalKey.ArrowRight);
            Assert.Same(expected, source.RowSelection!.SelectedItem);
            Assert.True(grid.TryGetRow(childIndex)?.IsKeyboardFocusWithin);
            Assert.Same(runspace.ResultRows[occurrence], runspace.CurrentInspectorRawValue);
        });

        Assert.Equal(new Size(700, 560), shell.Window.ClientSize);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(shell.Window, "results-keyboard-child-700.png", shell.ContentRoot)));

        Press(shell.Window, Key.Enter, PhysicalKey.Enter);
        await UiTestHost.WaitForAsync(() => runspace.IsHierarchicalResultsMode &&
            ReferenceEquals(runspace.SelectedHierarchicalResultNode, expectedRoot) && hierarchy.IsKeyboardFocusWithin);
        Assert.Same(expected, source.RowSelection!.SelectedItem);
        Assert.True(source.Rows.ModelIndexToRowIndex(FirstChild) >= 0);
    }

    [AvaloniaTheory]
    [InlineData("selection approval")]
    [InlineData("selection veto")]
    [InlineData("selection away and back")]
    [InlineData("child realization")]
    [InlineData("focus during realization")]
    [InlineData("after focus handoff")]
    public async Task ACapturedRightArrowCannotOverrideNewerSelectionOrFocus(string phase)
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (runspace, grid, command, _) = await PopulateAsync(shell);
        var source = runspace.GroupedResultsTreeSource!;
        var toCommand = phase is "focus during realization" or "after focus handoff";
        var expectedPath = phase is "selection approval" or "child realization" or "after focus handoff" ? SecondChild : GroupPath;
        Assert.True(source.TryGetModelAt(expectedPath, out var expected));

        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            ExpandFocusedGroup(shell.Window, grid);
            var childIndex = source.Rows.ModelIndexToRowIndex(FirstChild);
            Assert.Null(grid.TryGetRow(childIndex));
            var redirected = false;
            void Redirect(bool select, bool returnToGroup = false)
            {
                Assert.False(redirected);
                redirected = true;
                if (select)
                {
                    source.RowSelection!.SelectedIndex = SecondChild;
                    if (returnToGroup)
                    {
                        source.RowSelection.SelectedIndex = GroupPath;
                    }
                }
                if (toCommand)
                {
                    Assert.True(command.Focus());
                }
            }

            void OnSelectionChanging(object? sender, System.ComponentModel.CancelEventArgs e)
            {
                if (phase is "selection approval" or "selection away and back")
                {
                    Redirect(select: true, returnToGroup: phase == "selection away and back");
                }
                else if (phase == "selection veto")
                {
                    e.Cancel = true;
                    Redirect(select: false);
                }
            }

            void OnRowPrepared(object? sender, TreeDataGridRowEventArgs e)
            {
                if (!redirected && phase is "child realization" or "focus during realization" && e.RowIndex == childIndex)
                {
                    Redirect(select: phase == "child realization");
                }
            }

            grid.SelectionChanging += OnSelectionChanging;
            grid.RowPrepared += OnRowPrepared;
            try
            {
                Press(shell.Window, Key.Right, PhysicalKey.ArrowRight);
                if (phase == "after focus handoff")
                {
                    Assert.True(grid.TryGetRow(childIndex)?.IsKeyboardFocusWithin);
                    Redirect(select: true);
                }
                Assert.True(redirected);
            }
            finally
            {
                grid.SelectionChanging -= OnSelectionChanging;
                grid.RowPrepared -= OnRowPrepared;
            }
        });

        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
        Assert.True(toCommand ? command.IsFocused : grid.TryGetRow(GroupIndex)?.IsKeyboardFocusWithin == true);
        Assert.Same(expected, source.RowSelection!.SelectedItem);
        Assert.Same(((ResultTreeNodeViewModel)expected!).Row, runspace.SelectedResultRow);
    }

    private static async Task<(RunspaceTabViewModel Runspace, TreeDataGrid Grid, TextBox Command, TreeDataGrid Hierarchy)> PopulateAsync(UiShellHandle shell)
    {
        var window = shell.Window;
        window.Width = window.MinWidth;
        window.Height = window.MinHeight;
        window.SetSidebarPaneWidth(180);
        window.SetInspectorPaneWidth(220);
        var workspace = window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!;
        var grid = workspace.FindControl<TreeDataGrid>("ResultsTreeGrid")!;
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.ResultsExplorer;
        runspace.CommandText = """
            0..29 | ForEach-Object { [pscustomobject]@{ Team = 'Group {0:D2}' -f $_; Name = 'other' } }
            $same = [pscustomobject]@{ Team = 'Target'; Name = 'duplicate' }
            $same
            $same
            """;
        await shell.ViewModel.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.VisibleResultRows.Count == GroupIndex + 2);
        runspace.SelectedResultGrouping = "Team";
        await UiTestHost.WaitForAsync(() => grid.Rows?.Count == GroupIndex + 1 && grid.TryGetRow(0) is not null);
        await Dispatcher.UIThread.InvokeAsync(() => grid.RowsPresenter!.BringIntoView(GroupIndex));
        await UiTestHost.WaitForAsync(() => grid.TryGetRow(GroupIndex) is { Model: ResultTreeNodeViewModel { GroupKey: "Target" } } row &&
            row.TryGetCell(0) is { IsEffectivelyVisible: true });
        return (runspace, grid, workspace.FindControl<TextBox>("CommandBox")!,
            workspace.FindControl<TreeDataGrid>("HierarchicalResultsTreeGrid")!);
    }

    private static void ExpandFocusedGroup(Window window, TreeDataGrid grid)
    {
        grid.RowSelection!.SelectedIndex = GroupPath;
        var group = grid.TryGetRow(GroupIndex)!;
        var before = grid.Rows!.Count;
        Assert.True(group.TryGetCell(0)!.Focus(NavigationMethod.Directional));
        Press(window, Key.Right, PhysicalKey.ArrowRight);
        Assert.True(group.IsKeyboardFocusWithin);
        Assert.Equal(GroupPath, grid.RowSelection.SelectedIndex);
        Assert.Equal(before + 2, grid.Rows.Count);
    }

    private static void Press(Window window, Key key, PhysicalKey physicalKey)
    {
        window.KeyPress(key, RawInputModifiers.None, physicalKey, null);
        window.KeyRelease(key, RawInputModifiers.None, physicalKey, null);
    }
}
