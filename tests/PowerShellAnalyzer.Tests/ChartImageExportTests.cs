using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using LiveChartsCore.Measure;
using LiveChartsCore.SkiaSharpView.Avalonia;
using PowerShellAnalyzer.App.Models;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Models;
using SkiaSharp;

namespace PowerShellAnalyzer.Tests;

public sealed class ChartImageExportTests
{
    [AvaloniaFact]
    public async Task ChartToolbarExportsTheSelectedPlotAndKeepsLegendWithItsRunspace()
    {
        var temp = Directory.CreateTempSubdirectory("psa-chart-image-");
        var picker = new ChartPathPicker();
        try
        {
            await using var shell = await UiTestHost.LaunchMainWindowAsync(temp.FullName, workspacePicker: picker);
            var (window, vm) = (shell.Window, shell.ViewModel);
            window.Width = 1120;
            var first = vm.SelectedRunspace!;
            first.SelectedWorkspaceTab = RunspaceWorkspaceTab.Chart;
            var actions = UiTestHost.FindRequiredDescendant<Button>(window, "ChartActionsButton");
            Assert.False(actions.IsEffectivelyEnabled);
            await RunAsync(first, """
                @(
                    [pscustomobject]@{ Site = 'North'; Completed = 34; Deferred = 6 }
                    [pscustomobject]@{ Site = 'East'; Completed = 28; Deferred = -4 }
                    [pscustomobject]@{ Site = 'South'; Completed = 41; Deferred = 9 }
                    [pscustomobject]@{ Site = 'West'; Completed = 32; Deferred = 3 }
                ) | Out-PSAchart
                """, 8);
            first.SelectedChartType = nameof(ChartKind.StackedColumn);
            var plot = UiTestHost.FindRequiredDescendant<CartesianChart>(window, "VerticalChartPlot");
            await UiTestHost.WaitForAsync(() => actions.IsEffectivelyEnabled && actions.Bounds.Width > 0 &&
                plot.IsEffectivelyVisible && plot.CoreChart.DrawMarginSize is { Width: > 10, Height: > 10 });
            Assert.True(first.ShowChartLegend);
            Assert.Equal(LegendPosition.Top, plot.LegendPosition);
            var delivery = first.LatestExecutionRequestId;
            var projection = first.CurrentChartProjection;
            var visible = Path.Combine(temp.FullName, "chart-with-legend.png");
            picker.Pick = () => Task.FromResult<string?>(visible);
            await InvokeChartActionAsync(window, "Save Chart Image as PNG...");
            await UiTestHost.WaitForAsync(() => first.ChartExportStatus.StartsWith("Saved chart image"));
            using var visibleImage = ReadImage(visible);
            Assert.Contains(visibleImage.Pixels, pixel => pixel == new SKColor(84, 164, 236));
            Assert.Contains(visibleImage.Pixels, pixel => pixel == new SKColor(56, 192, 154));
            Assert.EndsWith(".png", picker.LastSuggestion);
            File.Copy(visible, Path.Combine(shell.ContentRoot, "Agentworking", "UiSnapshots", "chart-exported-plot.png"), overwrite: true);

            var legend = await OpenChartActionAsync(window, "Show Legend");
            Assert.True(legend.IsChecked);
            await UiTestHost.CaptureAsync(window, "chart-image-export-toolbar.png", shell.ContentRoot);
            Click(TopLevel.GetTopLevel(legend)!, legend);
            Assert.False(first.ShowChartLegend);
            await UiTestHost.WaitForAsync(() => plot.LegendPosition == LegendPosition.Hidden);
            var hidden = Path.Combine(temp.FullName, "chart-no-legend.png");
            picker.Pick = () => Task.FromResult<string?>(Path.ChangeExtension(hidden, null));
            await InvokeChartActionAsync(window, "Save Chart Image as PNG...");
            await UiTestHost.WaitForAsync(() => first.ChartExportStatus.EndsWith(hidden, StringComparison.Ordinal));
            using var hiddenImage = ReadImage(hidden);
            var legendBand = visibleImage.Width * 100;
            Assert.False(visibleImage.Pixels.Take(legendBand).SequenceEqual(hiddenImage.Pixels.Take(legendBand)));
            Assert.Equal(delivery, first.LatestExecutionRequestId);
            Assert.Same(projection, first.CurrentChartProjection);

            await vm.NewRunspaceCommand.ExecuteAsync(null);
            var second = vm.SelectedRunspace!;
            second.SelectedWorkspaceTab = RunspaceWorkspaceTab.Chart;
            await RunAsync(second, "'Alpha','Beta' | ForEach-Object { [pscustomobject]@{ Name = $_; Total = 2 } } | Out-PSAchart", 2);
            second.SelectedChartType = nameof(ChartKind.Donut);
            var pie = UiTestHost.FindRequiredDescendant<PieChart>(window, "PieChartPlot");
            await UiTestHost.WaitForAsync(() => pie.IsEffectivelyVisible && second.ShowChartLegend);
            Assert.Equal(LegendPosition.Right, pie.LegendPosition);
            var piePath = Path.Combine(temp.FullName, "donut.png");
            picker.Pick = () => Task.FromResult<string?>(piePath);
            await InvokeChartActionAsync(window, "Save Chart Image as PNG...");
            await UiTestHost.WaitForAsync(() => second.ChartExportStatus.EndsWith(piePath, StringComparison.Ordinal));
            using var donut = ReadImage(piePath);
            Assert.Contains(donut.Pixels.GroupBy(color => color),
                swatch => swatch.Key != donut.GetPixel(0, 0) && swatch.Count() > 50_000);
            Assert.True(second.ShowChartLegend);
            vm.SelectedRunspace = first;
            await UiTestHost.WaitForAsync(() => plot.IsEffectivelyVisible && !first.ShowChartLegend);
            Assert.Equal(LegendPosition.Hidden, plot.LegendPosition);

            var occupied = Path.Combine(temp.FullName, "occupied.png");
            File.WriteAllText(occupied, "existing content");
            picker.Pick = () => Task.FromResult<string?>(occupied);
            await InvokeChartActionAsync(window, "Save Chart Image as PNG...");
            await UiTestHost.WaitForAsync(() => first.ChartExportStatus.Contains("already exists", StringComparison.Ordinal));
            Assert.Equal("existing content", File.ReadAllText(occupied));
            Assert.Empty(temp.GetFiles(".psa-chart-*.tmp"));

            var late = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
            picker.Pick = () => late.Task;
            await InvokeChartActionAsync(window, "Save Chart Image as PNG...");
            await UiTestHost.WaitForAsync(() => vm.ExportChartImageCommand.IsRunning);
            var stalePath = Path.Combine(temp.FullName, "wrong-runspace.png");
            vm.SelectedRunspace = second;
            late.SetResult(stalePath);
            await UiTestHost.WaitForAsync(() => !vm.ExportChartImageCommand.IsRunning);
            Assert.False(File.Exists(stalePath));

            async Task RunAsync(RunspaceTabViewModel runspace, string script, int count)
            {
                runspace.CommandText = script;
                await vm.RunCommandCommand.ExecuteAsync(null);
                await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.ChartPointCount == count);
            }
        }
        finally { temp.Delete(recursive: true); }
    }

    private static SKBitmap ReadImage(string path)
    {
        var image = SKBitmap.Decode(path);
        Assert.NotNull(image);
        Assert.Equal((ChartPngExporter.Width, ChartPngExporter.Height), (image.Width, image.Height));
        Assert.Equal(new SKColor(15, 20, 28), image.GetPixel(0, 0));
        return image;
    }

    internal static async Task InvokeChartActionAsync(Window window, string header)
    {
        var item = await OpenChartActionAsync(window, header);
        Click(TopLevel.GetTopLevel(item)!, item);
    }

    private static async Task<MenuItem> OpenChartActionAsync(Window window, string header)
    {
        var button = UiTestHost.FindRequiredDescendant<Button>(window, "ChartActionsButton");
        var menu = Assert.IsType<MenuFlyout>(button.Flyout);
        if (!menu.IsOpen) Click(window, button);
        var item = Assert.Single(menu.Items.OfType<MenuItem>(), item => Equals(item.Header, header));
        await UiTestHost.WaitForAsync(() => menu.IsOpen && item.IsEffectivelyVisible && item.Bounds.Width > 0);
        return item;
    }

    private static void Click(TopLevel root, Control control)
    {
        var point = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), root)!.Value;
        root.MouseDown(point, MouseButton.Left);
        root.MouseUp(point, MouseButton.Left);
    }

    internal sealed class ChartPathPicker : IWorkspacePathPicker
    {
        internal Func<Task<string?>> Pick { get; set; } = () => Task.FromResult<string?>(null);
        internal string LastSuggestion { get; private set; } = string.Empty;
        public Task<string?> PickChartImageSavePathAsync(Window owner, string suggestedName)
        {
            LastSuggestion = suggestedName;
            return Pick();
        }
        public Task<string?> PickFolderAsync(Window owner) => Task.FromResult<string?>(null);
        public Task<string?> PickFileAsync(Window owner) => Task.FromResult<string?>(null);
        public Task<string?> PickSavePathAsync(Window owner, string suggestedName) => Task.FromResult<string?>(null);
    }
}
