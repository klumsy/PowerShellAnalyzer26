using LiveChartsCore.Drawing;
using LiveChartsCore.Measure;
using LiveChartsCore.SkiaSharpView.Drawing.Geometries;
using LiveChartsCore.SkiaSharpView.Painting;
using LiveChartsCore.SkiaSharpView.SKCharts;
using LiveChartsCore.SkiaSharpView.VisualElements;
using PowerShellAnalyzer.Application.Models;
using SkiaSharp;

namespace PowerShellAnalyzer.App.Models;

internal static class ChartPngExporter
{
    internal const int Width = 1440;
    internal const int Height = 900;
    private static readonly SKColor Background = new(15, 20, 28);
    private static readonly SKColor Foreground = new(223, 233, 245);

    internal static async Task WriteAsync(string path, ChartProjection projection, ChartKind kind, bool showLegend,
        CancellationToken token)
    {
        if (File.Exists(path)) throw new IOException("The file already exists.");
        var png = await Task.Run(() => Render(projection, kind, showLegend), token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        var temporary = Path.Combine(Path.GetDirectoryName(path)!, $".psa-chart-{Guid.NewGuid():N}.tmp");
        var ownsTemporary = false;
        try
        {
            await using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write,
                FileShare.None, 4096, useAsync: true))
            {
                ownsTemporary = true;
                await stream.WriteAsync(png, token).ConfigureAwait(false);
            }
            token.ThrowIfCancellationRequested();
            File.Move(temporary, path, overwrite: false);
            ownsTemporary = false;
        }
        finally
        {
            if (ownsTemporary)
            {
                try { File.Delete(temporary); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            }
        }
    }

    private static byte[] Render(ChartProjection projection, ChartKind kind, bool showLegend)
    {
        // Live series and axes are stateful; never hand a worker those used by the Avalonia plot.
        var visuals = ChartVisualFactory.Build(projection, kind);
        foreach (var axis in visuals.XAxes.Concat(visuals.YAxes))
        {
            axis.TextSize = 16;
            axis.NameTextSize = 17;
        }
        var title = new DrawnLabelVisual(new LabelGeometry
        {
            Text = projection.Title,
            TextSize = 25,
            Padding = new(14),
            Paint = new SolidColorPaint(Foreground)
        });
        var legendPaint = new SolidColorPaint(Foreground);
        using var image = visuals.IsPie
            ? new SKPieChart
            {
                Width = Width, Height = Height, Series = visuals.Series, Title = title, Background = Background,
                LegendPosition = showLegend ? LegendPosition.Right : LegendPosition.Hidden,
                LegendTextSize = 15, LegendTextPaint = legendPaint,
            }.GetImage()
            : new SKCartesianChart
            {
                Width = Width, Height = Height, Series = visuals.Series, Title = title, Background = Background,
                XAxes = visuals.XAxes, YAxes = visuals.YAxes,
                LegendPosition = showLegend ? LegendPosition.Top : LegendPosition.Hidden,
                LegendTextSize = 15, LegendTextPaint = legendPaint,
            }.GetImage();
        using var encoded = image.Encode(SKEncodedImageFormat.Png, 100);
        return encoded?.ToArray() ?? throw new InvalidOperationException("Skia could not encode the chart as PNG.");
    }
}
