using LiveChartsCore.Defaults;
using LiveChartsCore.SkiaSharpView;
using PowerShellAnalyzer.App.Models;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Application.Services;
using SkiaSharp;

namespace PowerShellAnalyzer.Tests;

public sealed class WeightedChartTests
{
    [Fact]
    public void ExplicitBubblePointsKeepRawMeasuresAndOriginalOrdinals()
    {
        var service = new ChartProjectionService();
        var projection = service.Project([
            "not a point", new { Name = "Ridge", Y = -2.5, Size = 4, X = 1.25 },
            new { Name = "No weight", X = 3, Y = 8, Size = 0 }, new { Name = "No Y", X = 4, Size = 12 },
            new { Name = "Infinity", X = 5, Y = 10, Size = double.PositiveInfinity },
            new { Name = "Cove", X = -8, Y = 12, Size = 64 }
        ]);
        Assert.Equal(new ChartBubbleColumns("X", "Y", "Size"), projection.BubbleColumns);
        Assert.Equal(ChartKind.Bubble, projection.SupportedKinds[0]);
        Assert.Equal(4, projection.OmittedBubbleRows);
        Assert.Equal(new[] { (1.25, -2.5, 4d, 1), (-8d, 12d, 64d, 5) }, Assert.Single(projection.Series).Points
            .Select(point => (point.X, point.Y, point.Size!.Value, point.OutputIndex!.Value)));
        var visual = ChartVisualFactory.Build(projection, ChartKind.Bubble);
        Assert.Equal(new[] { 0.25d, 1d }, Assert.IsType<ScatterSeries<WeightedPoint>>(Assert.Single(visual.Series)).Values!
            .Select(point => point.Weight!.Value));
        Assert.Equal("X", Assert.Single(visual.XAxes).Name);
        Assert.Equal("Y", Assert.Single(visual.YAxes).Name);

        var ordinary = service.Project([new { X = 4, Y = 2, Size = 1, OtherMeasure = 5 }]);
        Assert.DoesNotContain(ChartKind.Bubble, ordinary.SupportedKinds);
        Assert.Contains(ChartKind.HeatMap, ordinary.SupportedKinds);
    }

    [Fact]
    public async Task HeatMapUsesACommonSignedScaleAndKeepsEveryMissingCellTransparentInExport()
    {
        var service = new ChartProjectionService();
        var projection = service.Project([
            new { Name = "Same", Supply = -5 }, new { Name = "Middle", Return = 0 }, new { Name = "Same", Supply = 5 }
        ]);
        var visual = ChartVisualFactory.Build(projection, ChartKind.HeatMap);
        var plotted = Assert.IsType<HeatSeries<WeightedPoint>>(Assert.Single(visual.Series));
        Assert.Equal(new[] { 0d, -1, 1, -1, 0.5, -1 }, plotted.Values!.Select(point => point.Weight!.Value));
        Assert.Equal(new[] { "Same", "Middle", "Same" }, Assert.Single(visual.XAxes).Labels);
        Assert.Equal(new[] { "Supply", "Return" }, Assert.Single(visual.YAxes).Labels);
        var constant = ChartVisualFactory.Build(service.Project([new { Name = "Stable", Supply = 3 }]), ChartKind.HeatMap);
        Assert.Equal(0.5, Assert.Single(Assert.IsType<HeatSeries<WeightedPoint>>(Assert.Single(constant.Series)).Values!).Weight);
        var extreme = ChartVisualFactory.Build(service.Project([-double.MaxValue, 0d, double.MaxValue]), ChartKind.HeatMap);
        Assert.Equal(new[] { 0d, 0.5, 1d }, Assert.IsType<HeatSeries<WeightedPoint>>(Assert.Single(extreme.Series)).Values!
            .Select(point => point.Weight!.Value));

        var directory = Directory.CreateTempSubdirectory("psa-heat-map-");
        try
        {
            var path = Path.Combine(directory.FullName, "heat-map.png");
            await ChartPngExporter.WriteAsync(path, projection, ChartKind.HeatMap, true, TestContext.Current.CancellationToken);
            using var image = SKBitmap.Decode(path);
            Assert.Equal(1440, image.Width);
            Assert.Contains(image.Pixels, color => color == new SKColor(36, 77, 121));
            Assert.Contains(image.Pixels, color => color == new SKColor(60, 191, 163));
            Assert.Contains(image.Pixels, color => color == new SKColor(255, 193, 102));
        }
        finally { directory.Delete(recursive: true); }
    }
}
