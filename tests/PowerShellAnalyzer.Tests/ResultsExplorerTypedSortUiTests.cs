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

namespace PowerShellAnalyzer.Tests;

public sealed class ResultsExplorerTypedSortUiTests
{
    [AvaloniaFact]
    public async Task GroupedGridSortsByNumbersAndDatesAndKeepsTheSelectedOccurrence()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        window.Width = 1440;
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        var workspace = UiTestHost.FindRequiredDescendant<RunspaceWorkspaceView>(window);
        var tabs = workspace.FindControl<TabControl>("ResultTabControl")!;
        var grid = workspace.FindControl<TreeDataGrid>("ResultsTreeGrid")!;
        var sort = workspace.FindControl<ComboBox>("ResultSortComboBox")!;
        var direction = workspace.FindControl<ToggleButton>("ResultSortDirectionToggle")!;
        runspace.CommandText = """
            $same = [pscustomobject]@{ Ordinal = 10; When = [datetime]'2025-01-01'; Lane = 'Build'; Name = 'release' }
            $same
            [pscustomobject]@{ Ordinal = 108; When = [datetime]'2024-02-01'; Lane = 'Build'; Name = 'restore' }
            [pscustomobject]@{ Ordinal = 2; When = [datetime]'2024-10-01'; Lane = 'Build'; Name = 'compile' }
            $same
            [pscustomobject]@{ Ordinal = 1; When = [datetime]'2024-12-01'; Lane = 'Inspect'; Name = 'report' }
            [pscustomobject]@{ Ordinal = 100; When = [datetime]'2024-11-01'; Lane = 'Build'; Name = 'package' }
            """;
        await shell.ViewModel.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.VisibleResultRows.Count == 6);
        tabs.SelectedIndex = (int)RunspaceWorkspaceTab.ResultsExplorer;
        runspace.SelectedResultGrouping = "Lane";
        await UiTestHost.WaitForAsync(() => FindRow(node => node is { IsGroup: true, GroupKey: "Build" }) is not null &&
            sort.IsEffectivelyVisible && sort.SelectedItem as string == "Type");
        Assert.True(sort.Focus());
        Press(Key.Down, PhysicalKey.ArrowDown);
        await UiTestHost.WaitForAsync(() => runspace.SelectedResultSortColumn == "Ordinal");
        Assert.Equal(new[] { 4, 2, 0, 3, 5, 1 }, VisibleOccurrences());

        var group = FindRow(node => node is { IsGroup: true, GroupKey: "Build" })!;
        Assert.Equal("Lane : Build (5 items)", Assert.IsType<ResultTreeNodeViewModel>(group.Model).Label);
        Click(group);
        await UiTestHost.WaitForAsync(() => group.IsSelected);
        Press(Key.Right, PhysicalKey.ArrowRight);
        await UiTestHost.WaitForAsync(() => DrawnBuildRows().SequenceEqual(new[] { 2, 0, 3, 5, 1 }));
        var duplicate = FindRow(node => node.Row?.OutputIndex == 3)!;
        Click(duplicate);
        await UiTestHost.WaitForAsync(() => duplicate.IsSelected && runspace.SelectedResultRow?.OutputIndex == 3 &&
            ReferenceEquals(runspace.ResultRows[3], runspace.CurrentInspectorRawValue));
        var oldPath = runspace.GroupedResultsTreeSource!.RowSelection!.SelectedIndex;
        await UiTestHost.CaptureAsync(window, "results-typed-sort-ordinal-1440.png", shell.ContentRoot);

        ToggleDirection();
        await UiTestHost.WaitForAsync(() => runspace.IsResultSortDescending &&
            DrawnBuildRows().SequenceEqual(new[] { 1, 5, 0, 3, 2 }) && FindRow(node => node.Row?.OutputIndex == 3)?.IsSelected == true);
        Assert.Equal(new[] { 1, 5, 0, 3, 2, 4 }, VisibleOccurrences());
        Assert.NotEqual(oldPath, runspace.GroupedResultsTreeSource!.RowSelection!.SelectedIndex);
        Assert.Equal(3, runspace.SelectedResultRow?.OutputIndex);

        ToggleDirection();
        await UiTestHost.WaitForAsync(() => !runspace.IsResultSortDescending);
        Assert.True(sort.Focus());
        Press(Key.Down, PhysicalKey.ArrowDown);
        await UiTestHost.WaitForAsync(() => runspace.SelectedResultSortColumn == "When" &&
            DrawnBuildRows().SequenceEqual(new[] { 1, 2, 5, 0, 3 }) && FindRow(node => node.Row?.OutputIndex == 3)?.IsSelected == true);
        Assert.Equal(new[] { 1, 2, 5, 4, 0, 3 }, VisibleOccurrences());
        Assert.Equal(3, runspace.SelectedResultRow?.OutputIndex);
        Assert.Same(runspace.ResultRows[3], runspace.CurrentInspectorRawValue);
        Assert.Equal("Lane : Build (5 items)", Assert.IsType<ResultTreeNodeViewModel>(FindRow(node => node is { IsGroup: true, GroupKey: "Build" })!.Model).Label);
        await UiTestHost.CaptureAsync(window, "results-typed-sort-date-1440.png", shell.ContentRoot);

        runspace.SelectedResultGrouping = "Ordinal";
        Press(Key.Up, PhysicalKey.ArrowUp);
        await UiTestHost.WaitForAsync(() => runspace.SelectedResultSortColumn == "Ordinal" &&
            DrawnGroups().SequenceEqual(new[] { "1", "2", "10", "100", "108" }));
        Assert.Equal("Ordinal : 10 (2 items)", Assert.IsType<ResultTreeNodeViewModel>(FindRow(node => node is { IsGroup: true, GroupKey: "10" })!.Model).Label);
        ToggleDirection();
        await UiTestHost.WaitForAsync(() => DrawnGroups().SequenceEqual(new[] { "108", "100", "10", "2", "1" }) &&
            FindRow(node => node.Row?.OutputIndex == 3)?.IsSelected == true);
        Assert.Equal(3, runspace.SelectedResultRow?.OutputIndex);
        Assert.Same(runspace.ResultRows[3], runspace.CurrentInspectorRawValue);

        int[] VisibleOccurrences() => runspace.VisibleResultRows.Select(row => row.OutputIndex).ToArray();

        IEnumerable<TreeDataGridRow> DrawnRows() => grid.GetVisualDescendants().OfType<TreeDataGridRow>()
            .Where(row => row.IsEffectivelyVisible && row.Bounds.Height > 0);

        TreeDataGridRow? FindRow(Func<ResultTreeNodeViewModel, bool> matches) => DrawnRows()
            .FirstOrDefault(row => row.Model is ResultTreeNodeViewModel node && matches(node));

        IEnumerable<int> DrawnBuildRows() => DrawnRows()
            .Where(row => row.Model is ResultTreeNodeViewModel { Row: not null } node && node.Row["Lane"] == "Build")
            .OrderBy(row => row.TranslatePoint(default, grid)?.Y)
            .Select(row => ((ResultTreeNodeViewModel)row.Model!).Row!.OutputIndex);

        IEnumerable<string> DrawnGroups() => DrawnRows().Where(row => row.Model is ResultTreeNodeViewModel { IsGroup: true })
            .OrderBy(row => row.TranslatePoint(default, grid)?.Y)
            .Select(row => ((ResultTreeNodeViewModel)row.Model!).GroupKey);

        void ToggleDirection()
        {
            Assert.True(direction.Focus());
            Press(Key.Space, PhysicalKey.Space, " ");
        }

        void Press(Key key, PhysicalKey physicalKey, string? text = null)
        {
            window.KeyPress(key, RawInputModifiers.None, physicalKey, text);
            window.KeyRelease(key, RawInputModifiers.None, physicalKey, text);
        }

        void Click(Control target)
        {
            var point = target.TranslatePoint(new Point(Math.Min(80, target.Bounds.Width / 2), target.Bounds.Height / 2), window)!.Value;
            window.MouseDown(point, MouseButton.Left);
            window.MouseUp(point, MouseButton.Left);
        }
    }
}
