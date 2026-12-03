using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using LiveChartsCore.Drawing;
using LiveChartsCore.Measure;
using LiveChartsCore.Defaults;
using LiveChartsCore.SkiaSharpView;
using LiveChartsCore.Kernel;
using LiveChartsCore.SkiaSharpView.Avalonia;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Tests;

public sealed class ChartLayoutUiTests
{
    [AvaloniaFact]
    public async Task StackedAxesKeepSparseCategoriesAndDataAndCsvAgreeWithThePlot()
    {
        var artifacts = Directory.CreateTempSubdirectory("psa-chart-series-");
        try
        {
            await using var shell = await UiTestHost.LaunchMainWindowAsync(artifactRoot: artifacts.FullName);
            var window = shell.Window;
            var vm = shell.ViewModel;
            var runspace = Assert.Single(vm.Runspaces);
            window.Width = 1200;
            window.Height = 780;
            runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.Chart;
            var splitter = UiTestHost.FindRequiredDescendant<GridSplitter>(window, "EditorSplitter");
            await UiTestHost.WaitForAsync(() => window.Bounds.Height == 780 && splitter.Bounds.Width > 100);
            var grip = Bounds(splitter, window).Center;
            window.MouseDown(grip, MouseButton.Left);
            window.MouseMove(grip + new Vector(0, 118));
            window.MouseUp(grip + new Vector(0, 118), MouseButton.Left);

            const string categorical = """
                @(
                    [pscustomobject]@{ Name = 'North hub'; Completed = 12; Deferred = 3 }
                    [pscustomobject]@{ Name = 'South quay'; Deferred = 7.123456 }
                    [pscustomobject]@{ Name = 'East pier'; Completed = 8; Deferred = -2 }
                    [pscustomobject]@{ Name = 'West depot'; Completed = 9; Deferred = 0 }
                ) | Out-PSAchart
                """;
            await RunAsync(categorical, 7);
            var picker = UiTestHost.FindRequiredDescendant<ComboBox>(window, "ChartTypePicker");
            var views = UiTestHost.FindRequiredDescendant<TabControl>(window, "ChartViews");
            var plot = UiTestHost.FindRequiredDescendant<CartesianChart>(window, "VerticalChartPlot");
            var labels = new[] { "North hub", "South quay", "East pier", "West depot" };
            Assert.Equal(labels, Assert.Single(plot.XAxes).Labels);
            Assert.Equal(new double?[] { 12, null, 8, 9 }, Assert.IsType<ColumnSeries<double?>>(plot.Series.First()).Values);
            Assert.DoesNotContain(nameof(ChartKind.Pie), runspace.ChartTypeOptions);

            await SelectKindAsync(ChartKind.StackedColumn);
            await WaitForPlotAsync(plot);
            var stack = plot.Series.Cast<StackedColumnSeries<double?>>().ToArray();
            Assert.Equal(new[] { "Completed", "Deferred" }, stack.Select(series => series.Name));
            Assert.Equal(new double?[] { 3, 7.123456, -2, 0 }, stack[1].Values);
            var deferred = ((LiveChartsCore.ISeries)stack[1]).Fetch(plot.CoreChart).ToArray();
            Assert.Equal((12d, 15d), (deferred[0].StackedValue!.Start, deferred[0].StackedValue!.End));
            Assert.Equal(-2d, deferred[2].StackedValue!.NegativeEnd);
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "chart-stacked-column.png", shell.ContentRoot)));

            await SelectKindAsync(ChartKind.Bar);
            var horizontal = UiTestHost.FindRequiredDescendant<CartesianChart>(window, "HorizontalChartPlot");
            Assert.All(horizontal.Series, series => Assert.IsType<RowSeries<double?>>(series));
            await SelectKindAsync(ChartKind.StackedBar);
            await WaitForPlotAsync(horizontal);
            Assert.All(horizontal.Series, series => Assert.IsType<StackedRowSeries<double?>>(series));
            Assert.Equal("Value", Assert.Single(horizontal.XAxes).Name);
            Assert.Equal(labels, Assert.Single(horizontal.YAxes).Labels);
            var horizontalStack = horizontal.Series.Last().Fetch(horizontal.CoreChart).First().StackedValue;
            Assert.NotNull(horizontalStack);
            Assert.Equal((12d, 15d), (horizontalStack.Start, horizontalStack.End));
            Assert.Null(MainWindowViewModel.ResolveChartPoint(runspace, horizontal.Series.First(), 1));
            Assert.Equal(2, MainWindowViewModel.ResolveChartPoint(runspace, horizontal.Series.Last(), 1)?.OutputNumber);
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "chart-stacked-bar.png", shell.ContentRoot)));

            var data = Assert.IsType<TabItem>(views.Items[1]);
            Click(window, data);
            var grid = UiTestHost.FindRequiredDescendant<DataGrid>(window, "ChartDataGrid");
            await UiTestHost.WaitForAsync(() => data.IsSelected && grid.IsEffectivelyVisible &&
                grid.GetVisualDescendants().OfType<DataGridRow>().Any(row => row.IsEffectivelyVisible && row.DataContext is ChartDataRow));
            Assert.Same(runspace.ChartDataRows, grid.ItemsSource);
            var south = Assert.Single(runspace.ChartDataRows, row => row.Label == "South quay");
            Assert.Equal(new ChartDataRow("Deferred", "South quay", 2, 7.123456, 1), south);
            Assert.Contains(new ChartDataRow("Deferred", "West depot", 4, 0, 3), runspace.ChartDataRows);
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "chart-multi-series-data.png", shell.ContentRoot)));
            await vm.ExportChartCommand.ExecuteAsync(null);
            var csv = Assert.Single(artifacts.GetFiles("chart-*.csv", SearchOption.AllDirectories));
            var rows = await File.ReadAllLinesAsync(csv.FullName, TestContext.Current.CancellationToken);
            Assert.Equal(runspace.ChartDataRows.Count + 1, rows.Length);
            Assert.Contains("Deferred,South quay,2,7.123456,7.123", rows);

            Click(window, Assert.IsType<TabItem>(views.Items[0]));
            await RunAsync(categorical, 7);
            Assert.Equal(nameof(ChartKind.StackedBar), runspace.SelectedChartType);
            const string coordinates = """
                [pscustomobject]@{ Name = 'Start'; Y = 2; X = 0.75 }
                [pscustomobject]@{ Name = 'Stop'; X = 41.5; Y = 11 }
                """;
            await RunAsync(coordinates, 2);
            Assert.Equal(nameof(ChartKind.Scatter), runspace.SelectedChartType);
            Assert.Equal("X", Assert.Single(plot.XAxes).Name);
            await SelectKindAsync(ChartKind.Line);
            var line = Assert.IsType<LineSeries<ObservablePoint>>(Assert.Single(plot.Series));
            Assert.Equal(new[] { (0.75, 2d), (41.5, 11d) }, line.Values!.Select(point => (point.X!.Value, point.Y!.Value)));

            async Task RunAsync(string input, int expectedPoints)
            {
                runspace.CommandText = input;
                await vm.RunCommandCommand.ExecuteAsync(null);
                await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.ChartPointCount == expectedPoints && runspace.HasChartData);
            }

            async Task SelectKindAsync(ChartKind kind)
            {
                var index = Array.IndexOf(runspace.ChartTypeOptions.ToArray(), kind.ToString());
                Assert.True(index >= 0);
                Click(window, picker);
                await UiTestHost.WaitForAsync(() => picker.IsDropDownOpen && picker.ContainerFromIndex(index) is { Bounds.Height: > 0 });
                var item = Assert.IsType<ComboBoxItem>(picker.ContainerFromIndex(index));
                Click(TopLevel.GetTopLevel(item)!, item);
                await UiTestHost.WaitForAsync(() => !picker.IsDropDownOpen && runspace.SelectedChartType == kind.ToString());
            }

            Task WaitForPlotAsync(CartesianChart chart)
            {
                chart.CoreChart.Update(new ChartUpdateParams { Throttling = false });
                return UiTestHost.WaitForAsync(() =>
                {
                    using var frame = window.CaptureRenderedFrame();
                    return chart.IsEffectivelyVisible && chart.CoreChart.Series.SequenceEqual(chart.Series) &&
                        chart.CoreChart.DrawMarginSize is { Width: > 0, Height: > 0 } && chart.CoreCanvas.IsValid && chart.CoreCanvas.DrawablesCount > 0;
                });
            }
        }
        finally
        {
            artifacts.Delete(recursive: true);
        }
    }

    [AvaloniaFact]
    public async Task CompactChartFitsAndSwitchesBetweenRealOutputAndAnEmptyState()
    {
        var artifacts = Directory.CreateTempSubdirectory("psa-chart-layout-");
        try
        {
            await using var shell = await UiTestHost.LaunchMainWindowAsync(artifactRoot: artifacts.FullName);
            var window = shell.Window;
            var vm = shell.ViewModel;
            var runspace = Assert.Single(vm.Runspaces);
            window.Width = 800;
            runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.Chart;
            await UiTestHost.WaitForAsync(() => window.Bounds.Width == 800 && runspace.ProviderItems.Count > 0 &&
                window.GetVisualDescendants().OfType<StackPanel>().Any(panel => panel is { Name: "ChartEmptyState", IsEffectivelyVisible: true }));

            var pane = Find<Grid>("ChartPane");
            var header = Find<Grid>("ChartHeader");
            var title = Find<TextBlock>("ChartTitle");
            var type = Find<ComboBox>("ChartTypePicker");
            var export = Find<Button>("ChartActionsButton");
            var summary = Find<TextBlock>("ChartSummary");
            var metrics = Find<Grid>("ChartMetrics");
            var body = Find<Border>("ChartBody");
            var views = Find<TabControl>("ChartViews");
            var empty = Find<StackPanel>("ChartEmptyState");
            AssertEmpty();
            AssertCompactHeader();
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "chart-empty-800.png", shell.ContentRoot)));

            runspace.CommandText = """
                [pscustomobject]@{ Name = 'North, A'; Count = 3.125 }
                [pscustomobject]@{ Name = 'South'; Count = 7.25 }
                [pscustomobject]@{ Name = 'West'; Count = 5.375 }
                """;
            await vm.RunCommandCommand.ExecuteAsync(null);
            await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.ChartPointCount == 3 && type.IsEffectivelyEnabled &&
                export.IsEffectivelyEnabled && ChartIsVisible<CartesianChart>());
            Assert.False(empty.IsEffectivelyVisible);
            Assert.True(views.IsEffectivelyVisible);
            Assert.Equal(15.75, runspace.ChartTotal);
            Assert.Equal(5.25, runspace.ChartAverage);
            Assert.Equal(3.125, runspace.ChartMinimum);
            Assert.Equal(7.25, runspace.ChartMaximum);
            Assert.Equal("3", Find<TextBlock>("ChartPointsValue").Text);
            AssertMetric("ChartTotalValue", 15.75);
            AssertMetric("ChartAverageValue", 5.25);
            AssertMetric("ChartMinimumValue", 3.125);

            var originalHeight = header.Bounds.Height;
            var plot = Find<CartesianChart>("VerticalChartPlot");
            Assert.Equal(LegendPosition.Top, plot.LegendPosition);
            foreach (var width in new[] { 800, 1440 })
            {
                window.Width = width;
                await UiTestHost.WaitForAsync(() => window.Bounds.Width == width && ChartIsVisible<CartesianChart>());
                AssertCompactHeader();
                Assert.Equal(originalHeight, header.Bounds.Height);
                Assert.True(summary.IsEffectivelyVisible && metrics.IsEffectivelyVisible);
                var summaryBounds = Bounds(summary, pane);
                Assert.Equal(pane.Bounds.Width, summaryBounds.Width, 1);
                Assert.InRange(summaryBounds.Top - Bounds(header, pane).Bottom, 3, 6);
                Assert.InRange(summary.TextLayout.TextLines.Count, 1, 2);
                Assert.All(summary.TextLayout.TextLines, line => Assert.False(line.HasCollapsed));
                Assert.InRange(Bounds(metrics, pane).Top - summaryBounds.Bottom, 3, 6);
                Assert.True(body.Bounds.Height > 200);
                await UiTestHost.WaitForAsync(() =>
                {
                    // Layout can finish before LiveCharts draws and settles the plot at this width.
                    using var frame = window.CaptureRenderedFrame();
                    return plot.CoreChart.DrawMarginSize is { Width: > 0, Height: > 0 } &&
                        Math.Abs(plot.CoreChart.ControlSize.Width - plot.Bounds.Width) <= 1 &&
                        plot.CoreCanvas.IsValid && plot.CoreCanvas.DrawablesCount > 0;
                });
                var axis = Assert.Single(plot.XAxes);
                Assert.Equal(new[] { "North, A", "South", "West" }, axis.Labels);
                var tickSpacing = Math.Abs(plot.ScaleDataToPixels(new LvcPointD(1, 0)).X -
                    plot.ScaleDataToPixels(new LvcPointD(0, 0)).X);
                var labelWidth = axis.GetPossibleSize(plot.CoreChart).Width;
                Assert.True(labelWidth > 0 && tickSpacing >= labelWidth + 2,
                    $"At {width}px, {axis.TextSize:F1}px labels measure {labelWidth:F1}px with {tickSpacing:F1}px between ticks.");
                Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, $"chart-populated-{width}.png", shell.ContentRoot)));
            }

            window.Width = 800;
            await UiTestHost.WaitForAsync(() => window.Bounds.Width == 800);
            var pieIndex = Array.IndexOf(runspace.ChartTypeOptions.ToArray(), nameof(ChartKind.Pie));
            Assert.True(pieIndex >= 0);
            Click(window, type);
            await UiTestHost.WaitForAsync(() => type.IsDropDownOpen && type.ContainerFromIndex(pieIndex) is { Bounds.Width: > 0 });
            var pieItem = Assert.IsType<ComboBoxItem>(type.ContainerFromIndex(pieIndex));
            Click(TopLevel.GetTopLevel(pieItem)!, pieItem);
            await UiTestHost.WaitForAsync(() => !type.IsDropDownOpen && runspace.SelectedChartType == nameof(ChartKind.Pie) && ChartIsVisible<PieChart>());
            Assert.False(ChartIsVisible<CartesianChart>());

            var data = Assert.IsType<TabItem>(views.Items[1]);
            Click(window, data);
            await UiTestHost.WaitForAsync(() => data.IsSelected && views.GetVisualDescendants().OfType<DataGrid>()
                .Any(grid => grid.IsEffectivelyVisible && grid.Bounds.Height > 160));
            var grid = views.GetVisualDescendants().OfType<DataGrid>().Single();
            Assert.Equal(new[] { "Output", "Series", "Label", "X", "Value" },
                grid.Columns.Where(column => column.IsVisible).Select(column => column.Header));
            Assert.Same(runspace.ChartDataRows, grid.ItemsSource);
            Assert.Equal(new[] { "North, A", "South", "West" }, runspace.ChartDataRows.Select(row => row.Label));

            Assert.True(type.Focus());
            Press(Key.Tab, PhysicalKey.Tab);
            Assert.True(export.IsFocused);
            Press(Key.Enter, PhysicalKey.Enter);
            Assert.True(Assert.IsType<MenuFlyout>(export.Flyout).IsOpen);
            await ChartImageExportTests.InvokeChartActionAsync(window, "Export Chart Data as CSV");
            await Assert.IsAssignableFrom<Task>(vm.ExportChartCommand.ExecutionTask);
            var csv = Assert.Single(artifacts.GetFiles("chart-*.csv", SearchOption.AllDirectories));
            Assert.Equal(new[] { "Series,Label,X,Y,DisplayValue", "Count,\"North, A\",1,3.125,3.125", "Count,South,2,7.25,7.25", "Count,West,3,5.375,5.375" },
                await File.ReadAllLinesAsync(csv.FullName, TestContext.Current.CancellationToken));
            Assert.Contains(csv.FullName, runspace.ChartExportStatus, StringComparison.Ordinal);

            runspace.CommandText = "$null | Out-Null";
            await vm.RunCommandCommand.ExecuteAsync(null);
            await UiTestHost.WaitForAsync(() => !runspace.IsBusy && empty.IsEffectivelyVisible);
            AssertEmpty();

            T Find<T>(string name) where T : Control => UiTestHost.FindRequiredDescendant<T>(window, name);

            bool ChartIsVisible<T>() where T : Control => views.GetVisualDescendants().OfType<T>()
                .Any(chart => chart.IsEffectivelyVisible && chart.Bounds.Width > 100 && chart.Bounds.Height > 160);

            void AssertEmpty()
            {
                Assert.True(empty.IsEffectivelyVisible);
                Assert.False(views.IsEffectivelyVisible || metrics.IsEffectivelyVisible || summary.IsEffectivelyVisible);
                Assert.DoesNotContain(views.GetVisualDescendants().OfType<Control>(),
                    chart => chart is CartesianChart or PieChart && chart.IsEffectivelyVisible);
                Assert.False(type.IsEffectivelyEnabled || export.IsEffectivelyEnabled);
                var message = empty.Children.OfType<TextBlock>().Select(text => text.Text).ToArray();
                Assert.Equal("No chart data", message[0]);
                Assert.Contains("numeric properties", message[1], StringComparison.Ordinal);
            }

            void AssertCompactHeader()
            {
                var titleBounds = Bounds(title, header);
                var typeBounds = Bounds(type, header);
                var exportBounds = Bounds(export, header);
                Assert.InRange(header.Bounds.Height, 22, 30);
                Assert.False(Assert.Single(title.TextLayout.TextLines).HasCollapsed);
                Assert.True(titleBounds.Right <= typeBounds.Left && typeBounds.Right <= exportBounds.Left);
                Assert.Equal(header.Bounds.Width, exportBounds.Right, 1);
                Assert.InRange(Math.Abs(titleBounds.Center.Y - typeBounds.Center.Y), 0, 1);
                Assert.InRange(Math.Abs(typeBounds.Center.Y - exportBounds.Center.Y), 0, 1);
                Assert.InRange(exportBounds.Width, 22, 26);
                Assert.InRange(exportBounds.Height, 22, 26);
                Assert.Equal("Chart type", AutomationProperties.GetName(type));
                Assert.Equal("Chart actions", AutomationProperties.GetName(export));
                Assert.Equal(AutomationProperties.GetName(export), ToolTip.GetTip(export));
            }

            void AssertMetric(string name, double value) =>
                Assert.Equal(value.ToString("0.###", CultureInfo.CurrentCulture), Find<TextBlock>(name).Text);

            void Press(Key key, PhysicalKey physicalKey)
            {
                window.KeyPress(key, RawInputModifiers.None, physicalKey, null);
                window.KeyRelease(key, RawInputModifiers.None, physicalKey, null);
            }
        }
        finally
        {
            artifacts.Delete(recursive: true);
        }
    }

    private static Rect Bounds(Control control, Visual root) => new(control.TranslatePoint(default, root)!.Value, control.Bounds.Size);

    private static void Click(TopLevel root, Control control)
    {
        var point = Bounds(control, root).Center;
        root.MouseDown(point, MouseButton.Left);
        root.MouseUp(point, MouseButton.Left);
    }
}
