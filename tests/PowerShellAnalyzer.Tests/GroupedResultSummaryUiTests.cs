using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.Tests;

public sealed class GroupedResultSummaryUiTests
{
    [AvaloniaFact]
    public async Task SummarizesTheFilteredGroupTreeAndCopiesAllCapturedStatsWithoutReplaying()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        var owner = shell.ViewModel;
        var runspace = Assert.Single(owner.Runspaces);
        await PopulateAsync(owner, runspace);
        var source = runspace.GroupedResultsTreeSource!;
        Assert.Equal(2, source.Rows.Count);
        Assert.Null(source.RowSelection!.SelectedItem);
        var delivery = runspace.LatestExecutionRequestId;
        var console = runspace.ConsoleTranscript;
        runspace.CommandText = "'pending workbench draft'";

        var summary = OpenSummary(window);
        var draft = Assert.IsType<ResultSummaryDraft>(summary.DataContext);
        await UiTestHost.WaitForAsync(() => draft.Rows.Count == 5);
        Assert.Equal("6 matching rows  |  Filter: Ready", draft.Coverage);
        Assert.Equal("Watts", draft.Measure?.Key);
        Assert.Equal(["Count only", "Watts", "Incidents"], draft.Measures.Select(column => column.Name));
        Assert.Equal(["Zone = North", "Team = Lab", "Team = Ops", "Zone = South", "Team = Ops"], draft.Rows.Select(row => row.Caption));
        Assert.Equal([0, 1, 1, 0, 1], draft.Rows.Select(row => row.Depth));
        var north = draft.Rows[0].Statistics;
        Assert.Equal((4, 2, "31", "15.5", "10.25", "20.75"),
            (north.Rows, north.Numbers, north.Sum?.Text, north.Average?.Text, north.Minimum?.Text, north.Maximum?.Text));
        Assert.Equal((2, 0), (draft.Rows[1].Statistics.Rows, draft.Rows[1].Statistics.Numbers));
        Assert.Null(draft.Rows[1].Statistics.Sum);
        Assert.Equal("9007199254740995", draft.Rows[3].Sum);

        summary.Width = summary.MinWidth;
        summary.Height = summary.MinHeight;
        var grid = summary.FindControl<DataGrid>("SummaryGrid")!;
        await UiTestHost.WaitForAsync(() => summary.ClientSize.Width == summary.MinWidth && grid.Columns.All(column => column.ActualWidth > 0));
        Assert.True(grid.Columns.Sum(column => column.ActualWidth) <= grid.Bounds.Width + 1);

        Click(summary, summary.FindControl<Button>("SummaryCopy")!);
        var notice = summary.FindControl<TextBlock>("SummaryNotice")!;
        await UiTestHost.WaitForAsync(() => notice.Text?.StartsWith("Summary CSV copied.", StringComparison.Ordinal) == true);
        var csv = await summary.Clipboard!.TryGetTextAsync();
        Assert.Contains("Zone = North,4,Watts,2,31,15.5,10.25,20.75,false", csv);
        Assert.Contains("Zone = North / Team = Lab,2,Watts,0,,,,,false", csv);
        Assert.Contains("Zone = South / Team = Ops,2,Watts,2,9007199254740995,4503599627370497.5,2,9007199254740993,false", csv);
        Assert.Same(source, runspace.GroupedResultsTreeSource);
        Assert.Equal(2, source.Rows.Count);
        Assert.Null(source.RowSelection.SelectedItem);
        Assert.Equal(delivery, runspace.LatestExecutionRequestId);
        Assert.Equal(console, runspace.ConsoleTranscript);
        Assert.Equal("'pending workbench draft'", runspace.CommandText);

        var measure = summary.FindControl<ComboBox>("SummaryMeasure")!;
        measure.SelectedIndex = 2;
        await UiTestHost.WaitForAsync(() => !draft.IsCalculating && draft.Rows.FirstOrDefault()?.Sum == "10");
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(summary, "grouped-results-summary.png", shell.ContentRoot)));
        measure.SelectedIndex = 0;
        await UiTestHost.WaitForAsync(() => !draft.IsCalculating && draft.Rows.Count == 5 && !draft.HasMeasure);
        Assert.Equal(2, grid.Columns.Count(column => column.IsVisible));
        Assert.Equal("Group,Rows\r\nZone = North,4\r\nZone = North / Team = Lab,2\r\nZone = North / Team = Ops,2\r\nZone = South,2\r\nZone = South / Team = Ops,2\r\n",
            await draft.BuildCsvAsync());

        runspace.SelectedResultSortColumn = "Incidents";
        Assert.False(summary.IsVisible);
        Assert.Null(await draft.BuildCsvAsync());
    }

    [AvaloniaFact]
    public async Task GroupRowMenuUsesTheExactChildUnderItsOwnParent()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (owner, window) = (shell.ViewModel, shell.Window);
        var runspace = Assert.Single(owner.Runspaces);
        await PopulateAsync(owner, runspace);
        var grid = UiTestHost.FindRequiredDescendant<TreeDataGrid>(window, "ResultsTreeGrid");
        var source = runspace.GroupedResultsTreeSource!;
        source.Expand(new IndexPath(1));
        var child = source.Items.Single(group => group.GroupKey == "South").Children.Single();
        TreeDataGridRow? row = null;
        await UiTestHost.WaitForAsync(() => (row = grid.GetVisualDescendants().OfType<TreeDataGridRow>()
            .FirstOrDefault(item => ReferenceEquals(item.Model, child)))?.TryGetCell(0) is { Bounds.Width: > 0 });
        Click(window, row!.TryGetCell(0)!, MouseButton.Right);
        await UiTestHost.WaitForAsync(() => row.ContextMenu?.IsOpen == true);
        var selectedAtMenu = source.RowSelection!.SelectedItem;
        var action = Assert.Single(row.ContextMenu!.Items.OfType<MenuItem>(), item => Equals(item.Header, "Summarize This Group..."));
        action.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        var summary = Assert.Single(window.OwnedWindows.OfType<ResultSummaryWindow>());
        var draft = Assert.IsType<ResultSummaryDraft>(summary.DataContext);
        await UiTestHost.WaitForAsync(() => draft.CanCopy);
        Assert.Equal("Zone = South / Team = Ops", draft.Scope);
        Assert.Equal(2, Assert.Single(draft.Rows).Statistics.Rows);
        Assert.Equal("9007199254740995", draft.Rows[0].Sum);
        Assert.Same(selectedAtMenu, source.RowSelection.SelectedItem);
        await owner.NewRunspaceCommand.ExecuteAsync(null);
        Assert.False(summary.IsVisible);
    }

    [AvaloniaFact]
    public async Task CountsEveryMatchingRowRatherThanSamplingForTheChart()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.ResultsExplorer;
        runspace.CommandText = "1..2049 | ForEach-Object { [pscustomobject]@{ Zone = 'Harbor'; Count = $_ } }";
        await shell.ViewModel.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.VisibleResultRows.Count == 2049);
        runspace.SetResultGroupingKeys(["Zone"]);
        Assert.False(shell.Window.FindControl<MenuItem>("SummarizeGroupedResultsMenuItem")!.IsEnabled);
        await UiTestHost.WaitForAsync(() => !runspace.IsGroupedResultsUpdating && shell.ViewModel.CanOpenGroupedResultSummary);
        Assert.Equal("Harbor", Assert.Single(runspace.GroupedResultsTreeSource!.Items).GroupKey);
        var dialog = OpenSummary(shell.Window);
        var summary = Assert.IsType<ResultSummaryDraft>(dialog.DataContext);
        await UiTestHost.WaitForAsync(() => summary.CanCopy);
        var rows = Assert.Single(summary.Rows).Statistics;
        Assert.Equal((2049, 2049, "2100225", "1025"), (rows.Rows, rows.Numbers, rows.Sum?.Text, rows.Average?.Text));
        dialog.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        Assert.False(dialog.IsVisible);
    }

    private static ResultSummaryWindow OpenSummary(MainWindow window)
    {
        var menu = window.FindControl<MenuItem>("SummarizeGroupedResultsMenuItem")!;
        Assert.True(menu.IsEnabled);
        menu.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        return Assert.Single(window.OwnedWindows.OfType<ResultSummaryWindow>());
    }

    private static async Task PopulateAsync(MainWindowViewModel owner, RunspaceTabViewModel runspace)
    {
        runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.ResultsExplorer;
        runspace.CommandText = """
            [pscustomobject]@{ Name='Beacon 1'; Zone='North'; Team='Ops'; Status='Ready'; Watts=[decimal]10.25; Incidents=1 }
            [pscustomobject]@{ Name='Beacon 2'; Zone='North'; Team='Ops'; Status='Ready'; Watts=[decimal]20.75; Incidents=2 }
            [pscustomobject]@{ Name='Bench 1'; Zone='North'; Team='Lab'; Status='Ready'; Watts='99'; Incidents=3 }
            [pscustomobject]@{ Name='Bench 2'; Zone='North'; Team='Lab'; Status='Ready'; Watts=[double]::PositiveInfinity; Incidents=4 }
            [pscustomobject]@{ Name='Pier 1'; Zone='South'; Team='Ops'; Status='Ready'; Watts=9007199254740993L; Incidents=3 }
            [pscustomobject]@{ Name='Pier 2'; Zone='South'; Team='Ops'; Status='Ready'; Watts=2; Incidents=1 }
            [pscustomobject]@{ Name='Old pier'; Zone='South'; Team='Ops'; Status='Archived'; Watts=500; Incidents=99 }
            """;
        await owner.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.VisibleResultRows.Count == 7);
        runspace.SetResultGroupingKeys(["Zone", "Team"]);
        Assert.True(await owner.SetGroupedResultFilterAsync(runspace, "Ready", () => true, TestContext.Current.CancellationToken));
    }

    private static void Click(TopLevel window, Control control, MouseButton button = MouseButton.Left)
    {
        var point = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;
        window.MouseDown(point, button);
        window.MouseUp(point, button);
    }
}
