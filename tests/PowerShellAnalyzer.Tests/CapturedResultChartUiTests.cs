using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using LiveChartsCore.Kernel;
using LiveChartsCore.SkiaSharpView;
using LiveChartsCore.SkiaSharpView.Avalonia;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Tests;

public sealed class CapturedResultChartUiTests
{
    [AvaloniaFact]
    public async Task LaterChartWindowUsesExactFilteredGridOrderAndOriginalOutputs()
    {
        var dir = Directory.CreateTempSubdirectory("psa-chart-window-");
        try { await VerifyChartWindowAsync(dir); }
        finally { dir.Delete(recursive: true); }
    }

    private static async Task VerifyChartWindowAsync(DirectoryInfo dir)
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync(dir.FullName);
        var (window, vm) = (shell.Window, shell.ViewModel);
        window.Width = 900;
        var runspace = vm.SelectedRunspace!;
        runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.ResultsExplorer;
        runspace.CommandText = """
            foreach ($n in 1..80) {
                [pscustomobject]@{
                    Name = 'Relay {0:00}' -f $n
                    Zone = if ($n % 2 -eq 0) { 'North' } else { 'South' }
                    State = if ($n % 9 -eq 0) { 'Archived' } else { 'Ready' }
                    Reading = $n
                }
            }
            """;
        await vm.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => vm.CanChartGroupedResults(runspace) && runspace.VisibleResultRows.Count == 80);
        runspace.SetResultGroupingKeys(["Zone"]);
        runspace.SelectedResultSortColumn = "Reading";
        runspace.IsResultSortDescending = true;
        await UiTestHost.WaitForAsync(() => vm.CanChartGroupedResults(runspace));
        Assert.True(await vm.SetGroupedResultFilterAsync(runspace, "Ready", () => true, TestContext.Current.CancellationToken));
        var source = runspace.GroupedResultsTreeSource!;
        var execution = runspace.LatestExecutionRequestId;
        var order = Enumerable.Range(1, 80).Where(n => n % 9 != 0).OrderBy(n => n % 2).ThenByDescending(n => n).ToArray();
        Assert.All(source.Items, node => Assert.False(node.IsGroupExpanded));
        window.FindControl<MenuItem>("ChartGroupedResultsMenuItem")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        var dialog = Assert.Single(window.OwnedWindows.OfType<ResultChartWindow>());
        var draft = Assert.IsType<ResultChartDraft>(dialog.DataContext);
        var next = UiTestHost.FindRequiredDescendant<Button>(dialog, "ResultChartNextWindow");
        await UiTestHost.WaitForAsync(() => next.IsEffectivelyEnabled && next.Bounds.Width > 0);
        Click(dialog, next, MouseButton.Left);
        Assert.Equal("Rows 33-64 of 72 matching rows", draft.Coverage);
        Click(dialog, next, MouseButton.Left);
        Assert.Equal("Rows 65-72 of 72 matching rows", draft.Coverage);
        Assert.False(next.IsEffectivelyEnabled);
        var start = UiTestHost.FindRequiredDescendant<TextBox>(dialog, "ResultChartStartRow");
        Assert.True(start.Focus());
        start.SelectAll();
        dialog.KeyTextInput("73");
        Assert.False(dialog.FindControl<Button>("CreateResultChartButton")!.IsEffectivelyEnabled);
        start.SelectAll();
        dialog.KeyTextInput("33");
        Assert.Equal("Rows 33-64 of 72 matching rows", draft.Coverage);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(dialog, "captured-chart-row-window.png", shell.ContentRoot)));
        Confirm(dialog);
        await UiTestHost.WaitForAsync(() => runspace.SelectedWorkspaceTab == RunspaceWorkspaceTab.Chart && runspace.IsCapturedResultsChart);
        Assert.Equal(order.Skip(32).Take(32).Select(n => (int?)n), runspace.ChartDataRows.Select(row => row.OutputNumber));
        Assert.Equal(order.Skip(32).Take(32).Select(n => (double)n), runspace.ChartDataRows.Select(row => row.Value));
        Assert.StartsWith("Rows 33-64 of 72", runspace.ChartSummaryText);
        Assert.True(vm.InspectChartSource(runspace, runspace.ChartDataRows[0]));
        Assert.Same(runspace.ResultRows[order[32] - 1], runspace.CurrentInspectorRawValue);
        Assert.Equal(execution, runspace.LatestExecutionRequestId);
        Assert.Same(source, runspace.GroupedResultsTreeSource);
        Assert.All(source.Items, node => Assert.False(node.IsGroupExpanded));
        await vm.ExportChartCommand.ExecuteAsync(null);
        var csv = await File.ReadAllLinesAsync(Assert.Single(dir.GetFiles("chart-*.csv", SearchOption.AllDirectories)).FullName,
            TestContext.Current.CancellationToken);
        Assert.Equal(33, csv.Length);
        Assert.StartsWith($"Reading,Relay {order[32]:00},1,{order[32]},", csv[1]);
        Assert.StartsWith($"Reading,Relay {order[63]:00},32,{order[63]},", csv[^1]);
        Assert.Equal(execution, runspace.LatestExecutionRequestId);
    }

    [AvaloniaFact]
    public async Task ChartsFilteredGroupOrderAndRestoresTheAutomaticSourceWithoutExecuting()
    {
        var dir = Directory.CreateTempSubdirectory("psa-captured-chart-");
        var pngPath = Path.Combine(dir.FullName, "captured-plot.png");
        var pathPicker = new ChartImageExportTests.ChartPathPicker { Pick = () => Task.FromResult<string?>(pngPath) };
        try
        {
            await using var shell = await UiTestHost.LaunchMainWindowAsync(dir.FullName, workspacePicker: pathPicker);
            var vm = shell.ViewModel;
            var window = shell.Window;
            window.Width = 1120;
            window.Height = 760;
            var splitter = UiTestHost.FindRequiredDescendant<GridSplitter>(window, "EditorSplitter");
            await UiTestHost.WaitForAsync(() => window.Bounds.Height == 760 && splitter.Bounds.Width > 100);
            var grip = splitter.TranslatePoint(new Point(splitter.Bounds.Width / 2, splitter.Bounds.Height / 2), window)!.Value;
            window.MouseDown(grip, MouseButton.Left);
            window.MouseMove(grip + new Vector(0, 138));
            window.MouseUp(grip + new Vector(0, 138), MouseButton.Left);
            var runspace = vm.SelectedRunspace!;
            await PopulateAsync(vm, runspace);
            vm.SetGroupedResultColumnVisible(runspace, "Budget", visible: false);
            runspace.CommandText = "'keep unfinished REPL draft'";
            var transcript = runspace.ConsoleTranscript;
            var delivery = runspace.LatestExecutionRequestId;
            var capture = runspace.GroupedResultsTreeSource!;
            Assert.All(capture.Items, node => Assert.False(node.IsGroupExpanded));

            var button = window.FindControl<MenuItem>("ChartGroupedResultsMenuItem")!;
            Assert.True(button.IsEnabled);
            button.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            var dialog = Assert.Single(window.OwnedWindows.OfType<ResultChartWindow>());
            var draft = Assert.IsType<ResultChartDraft>(dialog.DataContext);
            Assert.Equal("3 matching rows", draft.Coverage);
            Assert.Equal(["Requests", "Peak"], draft.Measures.Select(item => item.Key).ToArray());
            CheckBox? peak = null;
            await UiTestHost.WaitForAsync(() => (peak = dialog.GetVisualDescendants().OfType<CheckBox>()
                .FirstOrDefault(box => box.DataContext is ResultChartMeasure { Key: "Peak" })) is { Bounds.Width: > 0 });
            Click(dialog, peak!, MouseButton.Left);
            Assert.True(peak!.IsChecked);
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(dialog, "captured-chart-builder.png", shell.ContentRoot)));
            Confirm(dialog);
            await UiTestHost.WaitForAsync(() => runspace.SelectedWorkspaceTab == RunspaceWorkspaceTab.Chart && runspace.IsCapturedResultsChart);
            Assert.Equal(["Ridge Core", "Ridge Annex", "South Harbor"], runspace.CurrentChartProjection!.CategoryLabels);
            Assert.Contains(new ChartDataRow("Peak", "Ridge Annex", 2, 4.75, 0), runspace.ChartDataRows);
            Assert.DoesNotContain(runspace.ChartDataRows, row => row.Series == "Budget" || row.Label == "Ridge Closed" ||
                row.Series == "Peak" && row.Label == "Ridge Core");
            Assert.Equal(delivery, runspace.LatestExecutionRequestId);
            Assert.Equal(transcript, runspace.ConsoleTranscript);
            Assert.Equal("'keep unfinished REPL draft'", runspace.CommandText);
            Assert.Same(capture, runspace.GroupedResultsTreeSource);

            runspace.SelectedChartType = nameof(ChartKind.StackedColumn);
            var plot = UiTestHost.FindRequiredDescendant<CartesianChart>(window, "VerticalChartPlot");
            plot.AnimationsSpeed = TimeSpan.Zero;
            Assert.Equal(0d, Assert.Single(plot.YAxes).MinLimit);
            var series = plot.Series.Cast<StackedColumnSeries<double?>>().ToArray();
            Assert.Equal(new double?[] { 10, 12, 18 }, series[0].Values);
            Assert.Equal(new double?[] { null, 4.75, 6 }, series[1].Values);
            plot.CoreChart.Update(new ChartUpdateParams { Throttling = false });
            await UiTestHost.WaitForAsync(() =>
            {
                using var frame = window.CaptureRenderedFrame();
                return plot.IsEffectivelyVisible && plot.CoreChart.Series.SequenceEqual(plot.Series) &&
                    plot.CoreChart.DrawMarginSize is { Width: > 10, Height: > 10 } && plot.CoreCanvas.DrawablesCount > 0;
            });
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "captured-chart-1120.png", shell.ContentRoot)));
            await vm.ExportChartCommand.ExecuteAsync(null);
            var csv = await File.ReadAllLinesAsync(Assert.Single(dir.GetFiles("chart-*.csv", SearchOption.AllDirectories)).FullName,
                TestContext.Current.CancellationToken);
            Assert.Contains("Peak,Ridge Annex,2,4.75,4.75", csv);
            await ChartImageExportTests.InvokeChartActionAsync(window, "Save Chart Image as PNG...");
            await UiTestHost.WaitForAsync(() => runspace.ChartExportStatus.EndsWith(pngPath, StringComparison.Ordinal));
            using var png = SkiaSharp.SKBitmap.Decode(pngPath);
            Assert.Equal(1440, png.Width);
            Assert.Contains(png.Pixels, pixel => pixel == new SkiaSharp.SKColor(56, 192, 154));
            Assert.Equal(delivery, runspace.LatestExecutionRequestId);

            var reset = UiTestHost.FindRequiredDescendant<Button>(window, "RestoreAutomaticChartButton");
            Click(window, reset, MouseButton.Left);
            await UiTestHost.WaitForAsync(() => !runspace.IsCapturedResultsChart && runspace.ChartDataRows.Any(row => row.Label == "Ridge Closed"));
            Assert.Equal(delivery, runspace.LatestExecutionRequestId);

            runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.ResultsExplorer;
            var grid = UiTestHost.FindRequiredDescendant<TreeDataGrid>(window, "ResultsTreeGrid");
            TreeDataGridRow? north = null;
            await UiTestHost.WaitForAsync(() => (north = grid.GetVisualDescendants().OfType<TreeDataGridRow>()
                .FirstOrDefault(view => view.Model is ResultTreeNodeViewModel { GroupKey: "North" }))?.TryGetCell(0) is { Bounds.Width: > 0 });
            Click(window, north!.TryGetCell(0)!, MouseButton.Right);
            await UiTestHost.WaitForAsync(() => north.ContextMenu?.IsOpen == true);
            var action = Assert.Single(north.ContextMenu!.Items.OfType<MenuItem>(), item => Equals(item.Header, "Chart This Group..."));
            action.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            var group = Assert.Single(window.OwnedWindows.OfType<ResultChartWindow>());
            var scope = Assert.IsType<ResultChartDraft>(group.DataContext);
            Assert.Equal("Group: Zone = North", scope.Scope);
            Assert.Equal("2 matching rows", scope.Coverage);
            Confirm(group);
            await UiTestHost.WaitForAsync(() => runspace.IsCapturedResultsChart);
            Assert.Equal(["Ridge Core", "Ridge Annex"], runspace.CurrentChartProjection!.CategoryLabels);
            Assert.Equal(delivery, runspace.LatestExecutionRequestId);

            runspace.CommandText = "[pscustomobject]@{ Name = 'Next output'; Requests = 30 }";
            await vm.RunCommandCommand.ExecuteAsync(null);
            await UiTestHost.WaitForAsync(() => !runspace.IsCapturedResultsChart &&
                runspace.CurrentChartProjection?.CategoryLabels.SequenceEqual(new[] { "Next output" }) == true);
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }

    [AvaloniaFact]
    public async Task ChangingTheGridOrRunspaceRetiresTheReviewedChart()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var vm = shell.ViewModel;
        var first = vm.SelectedRunspace!;
        await PopulateAsync(vm, first);
        var menu = shell.Window.FindControl<MenuItem>("ChartGroupedResultsMenuItem")!;
        menu.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        var obsolete = Assert.Single(shell.Window.OwnedWindows.OfType<ResultChartWindow>());
        first.IsResultSortDescending = !first.IsResultSortDescending;
        Assert.False(obsolete.IsVisible);
        Confirm(obsolete);
        Assert.False(first.IsCapturedResultsChart);

        await vm.NewRunspaceCommand.ExecuteAsync(null);
        var other = vm.SelectedRunspace!;
        vm.SelectedRunspace = first;
        menu.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        var switched = Assert.Single(shell.Window.OwnedWindows.OfType<ResultChartWindow>());
        vm.SelectedRunspace = other;
        Assert.False(switched.IsVisible);
        Confirm(switched);
        Assert.False(first.IsCapturedResultsChart);
        Assert.False(other.IsCapturedResultsChart);
    }

    private static async Task PopulateAsync(MainWindowViewModel owner, RunspaceTabViewModel runspace)
    {
        runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.ResultsExplorer;
        runspace.CommandText = """
            [pscustomobject]@{ Name = 'Ridge Annex'; Zone = 'North'; Status = 'Ready'; Requests = 12; Peak = 4.75; Budget = 70 }
            [pscustomobject]@{ Name = 'South Harbor'; Zone = 'South'; Status = 'Ready'; Requests = 18; Peak = 6; Budget = 80 }
            [pscustomobject]@{ Name = 'Ridge Core'; Zone = 'North'; Status = 'Ready'; Requests = 10; Budget = 50 }
            [pscustomobject]@{ Name = 'Ridge Closed'; Zone = 'North'; Status = 'Archived'; Requests = 7; Peak = 2; Budget = 30 }
            """;
        await owner.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.VisibleResultRows.Count == 4);
        runspace.SetResultGroupingKeys(["Zone"]);
        runspace.SelectedResultSortColumn = "Requests";
        runspace.IsResultSortDescending = false;
        Assert.True(await owner.SetGroupedResultFilterAsync(runspace, "Ready", () => true, TestContext.Current.CancellationToken));
    }

    private static void Confirm(Window dialog) => dialog.FindControl<Button>("CreateResultChartButton")!
        .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static void Click(TopLevel owner, Control control, MouseButton button)
    {
        var point = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), owner)!.Value;
        owner.MouseDown(point, button);
        owner.MouseUp(point, button);
    }
}
