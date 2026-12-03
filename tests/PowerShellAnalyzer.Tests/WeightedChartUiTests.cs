using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using LiveChartsCore.Defaults;
using LiveChartsCore.Drawing;
using LiveChartsCore.Kernel;
using LiveChartsCore.Measure;
using LiveChartsCore.SkiaSharpView.Avalonia;
using PowerShellAnalyzer.App.Models;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Models;
using SkiaSharp;

namespace PowerShellAnalyzer.Tests;

public sealed class WeightedChartUiTests
{
    [AvaloniaFact]
    public async Task HeatMapShowsAGapAndClickingADuplicateLabelInspectsTheExactOutput()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (window, vm) = (shell.Window, shell.ViewModel);
        var runspace = vm.SelectedRunspace!;
        window.Width = 1280;
        window.Height = 870;
        runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.Chart;
        const string script = """
            [pscustomobject]@{ Name = 'North'; Site = 'Ridge'; Supply = -5; Return = 9; Reserve = 6 }
            [pscustomobject]@{ Name = 'South'; Site = 'Quay'; Return = 0; Reserve = 2 }
            [pscustomobject]@{ Name = 'North'; Site = 'Cove'; Supply = 8; Return = 5; Reserve = 3 }
            [pscustomobject]@{ Name = 'East'; Site = 'Jetty'; Supply = 2; Return = -1; Reserve = 4 }
            """;
        vm.SelectedDocument!.Text = "#region @1 Signed measurements with a missing sensor\n" + script + "\n#endregion";
        runspace.CommandText = script;
        await vm.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.ChartTypeOptions.Contains(nameof(ChartKind.HeatMap)));
        var execution = runspace.LatestExecutionRequestId;
        var picker = UiTestHost.FindRequiredDescendant<ComboBox>(window, "ChartTypePicker");
        picker.SelectedItem = nameof(ChartKind.HeatMap);
        var chart = UiTestHost.FindRequiredDescendant<CartesianChart>(window, "VerticalChartPlot");
        var scale = UiTestHost.FindRequiredDescendant<StackPanel>(window, "HeatScale");
        Assert.True(scale.IsVisible);
        runspace.ShowChartLegend = false;
        Assert.False(scale.IsVisible);
        runspace.ShowChartLegend = true;
        await WaitForChartAsync(window, chart, new(1, 0));
        var series = Assert.IsType<LiveChartsCore.SkiaSharpView.HeatSeries<WeightedPoint>>(Assert.Single(chart.Series));
        Assert.Null(MainWindowViewModel.ResolveChartPoint(runspace, series, 1));
        Assert.Equal(3, MainWindowViewModel.ResolveChartPoint(runspace, series, 2)?.OutputNumber);
        Assert.Equal(2, MainWindowViewModel.ResolveChartPoint(runspace, series, 5)?.OutputNumber);
        ClickChart(window, chart, new(1, 0));
        Assert.Null(runspace.SelectedChartDataRow);
        await WaitForChartAsync(window, chart, new(2, 0));
        ClickChart(window, chart, new(2, 0));
        Assert.Equal(3, runspace.SelectedChartDataRow?.OutputNumber);
        await UiTestHost.WaitForAsync(() => ReferenceEquals(runspace.CurrentInspectorRawValue, runspace.ResultRows[2]));
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "chart-heat-map.png", shell.ContentRoot)));
        Assert.Equal(execution, runspace.LatestExecutionRequestId);
    }

    [AvaloniaFact]
    public async Task CapturedBubbleRolesValidateAndChartDataAndExportsKeepTheOriginalOutput()
    {
        var directory = Directory.CreateTempSubdirectory("psa-bubble-chart-");
        try
        {
            await using var shell = await UiTestHost.LaunchMainWindowAsync(directory.FullName);
            var (window, vm) = (shell.Window, shell.ViewModel);
            var runspace = vm.SelectedRunspace!;
            window.Width = 1280;
            window.Height = 870;
            runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.ResultsExplorer;
            const string script = """
                [pscustomobject]@{ Name = 'Cove'; Latency = 7; Throughput = 84; Requests = 625 }
                [pscustomobject]@{ Name = 'Ridge'; Latency = 18; Throughput = 52; Requests = 144 }
                [pscustomobject]@{ Name = 'Idle'; Latency = 24; Throughput = 22; Requests = 0 }
                [pscustomobject]@{ Name = 'Jetty'; Latency = 9; Throughput = 71; Requests = 324 }
                [pscustomobject]@{ Name = 'Quay'; Latency = 26; Throughput = 37; Requests = 64 }
                """;
            vm.SelectedDocument!.Text = "#region @1 Compare capture latency, throughput and load\n" + script + "\n#endregion";
            runspace.CommandText = script;
            await vm.RunCommandCommand.ExecuteAsync(null);
            await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.VisibleResultRows.Count == 5 && vm.CanOpenGroupedResultChart);
            var execution = runspace.LatestExecutionRequestId;
            runspace.SelectedResultSortColumn = "Latency";
            var menu = window.FindControl<MenuItem>("ChartGroupedResultsMenuItem")!;
            menu.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            var dialog = Assert.Single(window.OwnedWindows.OfType<ResultChartWindow>());
            var draft = Assert.IsType<ResultChartDraft>(dialog.DataContext);
            var toggle = dialog.FindControl<ToggleButton>("ResultChartBubble")!;
            await UiTestHost.WaitForAsync(() => toggle is { IsVisible: true, Bounds.Width: > 0 });
            Click(dialog, toggle);
            Assert.True(draft.UseBubble);
            var x = dialog.FindControl<ComboBox>("ResultChartBubbleX")!;
            var y = dialog.FindControl<ComboBox>("ResultChartBubbleY")!;
            var size = dialog.FindControl<ComboBox>("ResultChartBubbleSize")!;
            x.SelectedItem = draft.Measures.Single(column => column.Key == "Latency");
            y.SelectedItem = x.SelectedItem;
            var create = dialog.FindControl<Button>("CreateResultChartButton")!;
            Assert.False(create.IsEnabled);
            y.SelectedItem = draft.Measures.Single(column => column.Key == "Throughput");
            size.SelectedItem = draft.Measures.Single(column => column.Key == "Requests");
            Assert.True(create.IsEnabled);
            await UiTestHost.WaitForAsync(() => size is { IsEffectivelyVisible: true, Bounds.Width: > 0 });
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(dialog, "chart-bubble-roles.png", shell.ContentRoot)));
            Click(dialog, create);
            await UiTestHost.WaitForAsync(() => runspace.SelectedWorkspaceTab == RunspaceWorkspaceTab.Chart &&
                runspace.SelectedChartType == nameof(ChartKind.Bubble));
            Assert.Equal(new[] { 1, 4, 2, 5 }, runspace.ChartDataRows.Select(row => row.OutputNumber!.Value));
            Assert.Equal(new[] { 625d, 324d, 144d, 64d }, runspace.ChartDataRows.Select(row => row.Size!.Value));
            Assert.Contains("1 with missing coordinates or invalid size omitted", runspace.ChartSummaryText);
            var chart = UiTestHost.FindRequiredDescendant<CartesianChart>(window, "VerticalChartPlot");
            await WaitForChartAsync(window, chart, new(9, 71));
            Assert.Equal("Latency", Assert.Single(chart.XAxes).Name);
            Assert.Equal("Throughput", Assert.Single(chart.YAxes).Name);
            var largest = chart.ScaleDataToPixels(new(7, 84));
            Assert.True(largest.Y - chart.CoreChart.DrawMarginLocation.Y >= 18);
            ClickChart(window, chart, new(9, 71));
            Assert.Equal(4, runspace.SelectedChartDataRow?.OutputNumber);
            await UiTestHost.WaitForAsync(() => ReferenceEquals(runspace.CurrentInspectorRawValue, runspace.ResultRows[3]));
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "chart-bubble.png", shell.ContentRoot)));

            UiTestHost.FindRequiredDescendant<TabControl>(window, "ChartViews").SelectedIndex = 1;
            var grid = UiTestHost.FindRequiredDescendant<DataGrid>(window, "ChartDataGrid");
            Assert.True(grid.Columns.Single(column => column.Header is "Size").IsVisible);
            var pngPath = Path.Combine(directory.FullName, "bubble.png");
            await ChartPngExporter.WriteAsync(pngPath, runspace.CurrentChartProjection!, ChartKind.Bubble, true,
                TestContext.Current.CancellationToken);
            using var image = SKBitmap.Decode(pngPath);
            Assert.Equal(1440, image.Width);
            Assert.Contains(image.Pixels, pixel => pixel == new SKColor(137, 235, 219));
            await vm.ExportChartCommand.ExecuteAsync(null);
            var csv = await File.ReadAllLinesAsync(Assert.Single(directory.GetFiles("chart-*.csv", SearchOption.AllDirectories)).FullName,
                TestContext.Current.CancellationToken);
            Assert.Equal("Series,Label,X,Y,DisplayValue,Size,Output", csv[0]);
            Assert.Contains("Throughput,Jetty,9,71,71,324,4", csv);
            Assert.Equal(execution, runspace.LatestExecutionRequestId);
        }
        finally { directory.Delete(recursive: true); }
    }

    private static Task WaitForChartAsync(Window window, CartesianChart chart, LvcPointD target)
    {
        chart.AnimationsSpeed = TimeSpan.Zero;
        chart.CoreChart.Update(new ChartUpdateParams { Throttling = false });
        return UiTestHost.WaitForAsync(() =>
        {
            using var frame = window.CaptureRenderedFrame();
            return chart.IsEffectivelyVisible && chart.CoreChart.Series.SequenceEqual(chart.Series) &&
                chart.CoreChart.DrawMarginSize is { Width: > 10, Height: > 10 } &&
                chart.GetPointsAt(chart.ScaleDataToPixels(target), FindingStrategy.ExactMatch, FindPointFor.PointerDownEvent).Any();
        });
    }

    private static void ClickChart(Window window, CartesianChart chart, LvcPointD target)
    {
        var pixel = chart.ScaleDataToPixels(target);
        var point = chart.TranslatePoint(new(pixel.X, pixel.Y), window)!.Value;
        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);
    }

    private static void Click(Window window, Control button)
    {
        var point = button.TranslatePoint(new(button.Bounds.Width / 2, button.Bounds.Height / 2), window)!.Value;
        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);
    }
}
