using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using LiveChartsCore.Drawing;
using LiveChartsCore.Kernel;
using LiveChartsCore.Measure;
using LiveChartsCore.SkiaSharpView.Avalonia;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Tests;

public sealed class ChartSourceUiTests
{
    [AvaloniaFact]
    public async Task ClickingDuplicateLabelBarOrUsingChartDataInspectsTheExactObjectWithoutRunningPowerShell()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (window, vm) = (shell.Window, shell.ViewModel);
        var runspace = vm.SelectedRunspace!;
        window.Width = 1110;
        window.Height = 780;
        runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.Chart;
        vm.IsPropertyPaneVisible = false;
        runspace.CommandText = """
            'preamble'
            [pscustomobject]@{ Name = 'Relay'; Site = 'Ridge'; Watts = 14 }
            'commentary'
            [pscustomobject]@{ Name = 'Relay'; Site = 'Harbor'; Watts = 38 }
            """;
        await vm.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.ChartDataRows.Count == 2);
        Assert.Equal(new int?[] { 2, 4 }, runspace.ChartDataRows.Select(row => row.OutputNumber));
        var delivery = runspace.LatestExecutionRequestId;
        var transcript = runspace.ConsoleTranscript;
        runspace.CommandText = "# existing draft";
        var plot = UiTestHost.FindRequiredDescendant<CartesianChart>(window, "VerticalChartPlot");
        await UiTestHost.WaitForAsync(() => window.Bounds.Width == 1110 && window.Bounds.Height == 780);
        await WaitForPlotAsync(window, plot);
        var target = new LvcPointD(1, 20);
        await UiTestHost.WaitForAsync(() => Hits(window, plot, target)
            .Any(point => point.Context.Entity?.MetaData?.EntityIndex == 1));
        var originalWidth = plot.Bounds.Width;
        ClickPlot(window, plot, target);
        Assert.Equal(4, runspace.SelectedChartDataRow?.OutputNumber);
        await UiTestHost.WaitForAsync(() => ReferenceEquals(runspace.CurrentInspectorRawValue, runspace.ResultRows[3]) &&
            runspace.InspectorEntries.Any(entry => entry.Name == "Site" && entry.DisplayValue == "Harbor"));
        Assert.True(vm.IsPropertyPaneVisible);
        Assert.Equal(4, runspace.SelectedChartDataRow?.OutputNumber);
        Assert.Equal(3, runspace.GetInspectedResultSource()?.OutputIndex);
        Assert.Equal(RunspaceWorkspaceTab.Chart, runspace.SelectedWorkspaceTab);
        await UiTestHost.WaitForAsync(() => plot.Bounds.Width < originalWidth);
        await WaitForPlotAsync(window, plot);
        await UiTestHost.WaitForAsync(() => Hits(window, plot, target).Any());
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "chart-plot-source-inspection.png", shell.ContentRoot)));

        runspace.SelectedChartType = nameof(ChartKind.Pie);
        var slices = runspace.ChartPieSeries.ToArray();
        Assert.Equal(2, slices.Length);
        Assert.Equal(2, MainWindowViewModel.ResolveChartPoint(runspace, slices[0], 0)?.OutputNumber);
        Assert.Equal(4, MainWindowViewModel.ResolveChartPoint(runspace, slices[1], 0)?.OutputNumber);
        runspace.SelectedChartType = nameof(ChartKind.Column);

        var grid = await ShowDataAsync(window);
        await UiTestHost.WaitForAsync(() => grid.IsEffectivelyVisible && ReferenceEquals(grid.SelectedItem, runspace.SelectedChartDataRow));
        var other = runspace.ChartDataRows[0];
        DataGridRow? firstRow = null;
        await UiTestHost.WaitForAsync(() => (firstRow = grid.GetVisualDescendants().OfType<DataGridRow>()
            .FirstOrDefault(row => ReferenceEquals(row.DataContext, other))) is { Bounds.Width: > 0 });
        Click(window, firstRow!);
        await UiTestHost.WaitForAsync(() => ReferenceEquals(runspace.SelectedChartDataRow, other));
        window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        await UiTestHost.WaitForAsync(() => ReferenceEquals(runspace.CurrentInspectorRawValue, runspace.ResultRows[1]) &&
            runspace.InspectorEntries.Any(entry => entry.Name == "Site" && entry.DisplayValue == "Ridge"));
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "chart-data-source-inspection.png", shell.ContentRoot)));
        Assert.Equal(delivery, runspace.LatestExecutionRequestId);
        Assert.Equal(transcript, runspace.ConsoleTranscript);
        Assert.Equal("# existing draft", runspace.CommandText);
    }

    [AvaloniaFact]
    public async Task CapturedChartRespectsFiltersWhenRevealingAndRetiresOldRowsOnRerun()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (window, vm) = (shell.Window, shell.ViewModel);
        var runspace = vm.SelectedRunspace!;
        runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.ResultsExplorer;
        runspace.CommandText = """
            [pscustomobject]@{ Name = 'Relay'; Zone = 'Harbor'; State = 'Retired'; Watts = 30 }
            [pscustomobject]@{ Name = 'Relay'; Zone = 'Ridge'; State = 'Live'; Watts = 12 }
            """;
        await vm.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.VisibleResultRows.Count == 2);
        runspace.SelectedResultSortColumn = "Watts";
        var review = Assert.IsType<ResultChartReview>(vm.CaptureGroupedResultChart(runspace));
        Assert.True(await vm.ApplyGroupedResultChartAsync(review, review.Draft.CreateSettings()!, TestContext.Current.CancellationToken));
        Assert.Equal(new int?[] { 2, 1 }, runspace.ChartDataRows.Select(row => row.OutputNumber));
        var captured = runspace.ChartDataRows;
        runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.ResultsExplorer;
        runspace.SetResultGroupingKeys(["Zone"]);
        Assert.True(await vm.SetGroupedResultFilterAsync(runspace, "Live", () => true, TestContext.Current.CancellationToken));
        runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.Chart;
        var grid = await ShowDataAsync(window);
        await UiTestHost.WaitForAsync(() => grid.IsEffectivelyVisible);
        var reveal = UiTestHost.FindRequiredDescendant<Button>(window, "RevealChartSourceButton");
        grid.SelectedItem = captured[1];
        await UiTestHost.WaitForAsync(() => reveal.IsEffectivelyEnabled);
        Click(window, reveal);
        Assert.Contains("hidden by the Results filter", vm.StatusText);
        Assert.Equal(RunspaceWorkspaceTab.Chart, runspace.SelectedWorkspaceTab);
        Assert.True(vm.InspectChartSource(runspace, captured[1]));
        Assert.Same(runspace.ResultRows[0], runspace.CurrentInspectorRawValue);

        grid.SelectedItem = captured[0];
        Click(window, reveal);
        await UiTestHost.WaitForAsync(() =>
            runspace.SelectedWorkspaceTab == RunspaceWorkspaceTab.ResultsExplorer && runspace.SelectedResultRow?.OutputIndex == 1);
        Assert.Equal("Live", runspace.GroupedFilter?.Query);
        var hits = UiTestHost.FindRequiredDescendant<TreeDataGrid>(window, "ResultsTreeGrid");
        await UiTestHost.WaitForAsync(() => hits.IsKeyboardFocusWithin);

        runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.Chart;
        await vm.NewRunspaceCommand.ExecuteAsync(null);
        Assert.False(vm.InspectChartSource(runspace, captured[0]));
        vm.SelectedRunspace = runspace;
        runspace.CommandText = "[pscustomobject]@{ Name = 'Relay'; Watts = 999 }";
        await vm.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.ChartDataRows is [{ Value: 999 }]);
        Assert.Null(runspace.SelectedChartDataRow);
        Assert.False(vm.InspectChartSource(runspace, captured[0]));
        Assert.False(vm.InspectChartSource(runspace, captured[1]));
    }

    [AvaloniaFact]
    public async Task CoincidentScatterPointsDoNotGuessWhichOutputToInspect()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (window, vm) = (shell.Window, shell.ViewModel);
        var runspace = vm.SelectedRunspace!;
        runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.Chart;
        runspace.CommandText = """
            [pscustomobject]@{ Name = 'Ridge'; X = 3; Y = 7 }
            [pscustomobject]@{ Name = 'Harbor'; X = 3; Y = 7 }
            [pscustomobject]@{ Name = 'Bay'; X = 10; Y = 20 }
            """;
        await vm.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.ChartDataRows.Count == 3);
        var plot = UiTestHost.FindRequiredDescendant<CartesianChart>(window, "VerticalChartPlot");
        await WaitForPlotAsync(window, plot);
        var prior = runspace.CurrentInspectorRawValue;
        ClickPlot(window, plot, new(3, 7));
        Assert.Contains("Multiple outputs", vm.StatusText);
        Assert.Null(runspace.SelectedChartDataRow);
        Assert.Same(prior, runspace.CurrentInspectorRawValue);
        ClickPlot(window, plot, new(10, 20));
        Assert.Equal(3, runspace.SelectedChartDataRow?.OutputNumber);
    }

    private static async Task<DataGrid> ShowDataAsync(Window window)
    {
        var tabs = UiTestHost.FindRequiredDescendant<TabControl>(window, "ChartViews");
        tabs.SelectedIndex = 1;
        DataGrid? grid = null;
        await UiTestHost.WaitForAsync(() => (grid = window.GetVisualDescendants().OfType<DataGrid>()
            .FirstOrDefault(control => control.Name == "ChartDataGrid")) is { IsEffectivelyVisible: true, Bounds.Width: > 0 });
        return grid!;
    }

    private static Task WaitForPlotAsync(Window window, CartesianChart chart)
    {
        chart.AnimationsSpeed = TimeSpan.Zero;
        chart.CoreChart.Update(new ChartUpdateParams { Throttling = false });
        return UiTestHost.WaitForAsync(() =>
        {
            using var frame = window.CaptureRenderedFrame();
            return chart.IsEffectivelyVisible && chart.CoreChart.Series.SequenceEqual(chart.Series) &&
                chart.CoreChart.DrawMarginSize is { Width: > 10, Height: > 10 } && chart.CoreCanvas.DrawablesCount > 0;
        });
    }

    private static void ClickPlot(Window window, CartesianChart chart, LvcPointD coordinates)
    {
        var pixel = chart.ScaleDataToPixels(coordinates);
        var point = chart.TranslatePoint(new Point(pixel.X, pixel.Y), window)!.Value;
        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);
    }

    private static IEnumerable<ChartPoint> Hits(Window window, CartesianChart chart, LvcPointD coordinates)
    {
        using var frame = window.CaptureRenderedFrame();
        return chart.GetPointsAt(chart.ScaleDataToPixels(coordinates), FindingStrategy.ExactMatch, FindPointFor.PointerDownEvent).ToArray();
    }

    private static void Click(Window window, Control control)
    {
        var point = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;
        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);
    }
}
