using System.Globalization;
using LiveChartsCore;
using LiveChartsCore.Defaults;
using LiveChartsCore.Drawing;
using LiveChartsCore.Kernel;
using LiveChartsCore.Measure;
using LiveChartsCore.SkiaSharpView;
using LiveChartsCore.SkiaSharpView.Painting;
using PowerShellAnalyzer.Application.Models;
using SkiaSharp;

namespace PowerShellAnalyzer.App.Models;

internal sealed record ChartVisuals(ChartKind Kind, ISeries[] Series, Axis[] XAxes, Axis[] YAxes)
{
    internal bool IsPie => Kind is ChartKind.Pie or ChartKind.Donut;
    internal bool IsHorizontal => Kind is ChartKind.Bar or ChartKind.StackedBar;
}

internal static class ChartVisualFactory
{
    internal static readonly SKColor HeatLow = new(36, 77, 121);
    internal static readonly SKColor HeatMid = new(60, 191, 163);
    internal static readonly SKColor HeatHigh = new(255, 193, 102);

    internal static ChartKind SelectKind(ChartProjection projection, string name) =>
        Enum.TryParse<ChartKind>(name, true, out var kind) && projection.SupportedKinds.Contains(kind)
            ? kind : projection.SupportedKinds.FirstOrDefault();

    internal static ChartVisuals Build(ChartProjection projection, ChartKind kind)
    {
        if (!projection.HasData) return new(kind, [], [], []);
        if (kind == ChartKind.HeatMap) return BuildHeatMap(projection);
        var series = kind switch
        {
            ChartKind.Line when projection.UsesScatterCoordinates => BuildCoordinateLineSeries(projection),
            ChartKind.Line => BuildLineSeries(projection, filled: false),
            ChartKind.Area => BuildLineSeries(projection, filled: true),
            ChartKind.Pie => BuildPieSeries(projection, donut: false),
            ChartKind.Donut => BuildPieSeries(projection, donut: true),
            ChartKind.Scatter => BuildScatterSeries(projection),
            ChartKind.Bubble => BuildBubbleSeries(projection),
            _ => BuildBarSeries(projection, kind)
        };
        if (kind is ChartKind.Pie or ChartKind.Donut) return new(kind, series, [], []);

        var value = CreateChartAxis(projection.UsesScatterCoordinates ? projection.BubbleColumns?.Y ?? "Y" : "Value");
        if (kind is ChartKind.Bar or ChartKind.StackedBar or ChartKind.Column or ChartKind.StackedColumn)
        {
            var points = projection.Series.SelectMany(item => item.Points);
            if (points.All(point => point.Y >= 0)) value.MinLimit = 0;
            else if (points.All(point => point.Y <= 0)) value.MaxLimit = 0;
        }
        if (projection.UsesScatterCoordinates)
        {
            var x = CreateChartAxis(projection.BubbleColumns?.X ?? "X");
            if (kind == ChartKind.Bubble)
            {
                var points = projection.Series.SelectMany(item => item.Points).ToArray();
                LeaveBubbleRoom(x, points.Min(point => point.X), points.Max(point => point.X));
                LeaveBubbleRoom(value, projection.Minimum, projection.Maximum);
            }
            return new(kind, series, [x], [value]);
        }

        var horizontal = kind is ChartKind.Bar or ChartKind.StackedBar;
        var categories = CreateChartAxis(null);
        categories.Labels = projection.CategoryLabels.ToArray();
        categories.Padding = new(2);
        categories.LabelsDensity = 1.15f;
        categories.MinSeparators = 1;
        categories.IsInverted = horizontal;
        return horizontal ? new(kind, series, [value], [categories]) : new(kind, series, [categories], [value]);
    }

    private static Axis CreateChartAxis(string? name) => new()
    {
        Name = name,
        TextSize = 11,
        NameTextSize = 12,
        LabelsPaint = new SolidColorPaint(new SKColor(180, 193, 209)),
        NamePaint = new SolidColorPaint(new SKColor(180, 193, 209)),
        SeparatorsPaint = new SolidColorPaint(new SKColor(43, 55, 72)) { StrokeThickness = 1 }
    };

    private static readonly SKColor[] ChartColors = [new(84, 164, 236), new(56, 192, 154), new(238, 169, 90), new(220, 120, 145)];

    private static ISeries[] BuildBarSeries(ChartProjection projection, ChartKind kind) =>
        projection.Series.Select<ChartSeriesProjection, ISeries>((series, index) =>
        {
            var values = AlignChartValues(projection, series);
            var fill = new SolidColorPaint(ChartColors[index % ChartColors.Length]);
            return kind switch
            {
                ChartKind.Bar => new RowSeries<double?> { Name = series.Name, Values = values, MaxBarWidth = 32, Fill = fill },
                ChartKind.StackedBar => new StackedRowSeries<double?> { Name = series.Name, Values = values, MaxBarWidth = 32, Fill = fill },
                ChartKind.StackedColumn => new StackedColumnSeries<double?> { Name = series.Name, Values = values, MaxBarWidth = 32, Fill = fill },
                _ => new ColumnSeries<double?> { Name = series.Name, Values = values, MaxBarWidth = 32, Fill = fill }
            };
        }).ToArray();

    private static double?[] AlignChartValues(ChartProjection projection, ChartSeriesProjection series)
    {
        // A missing value must leave a gap, not shift later values into a different category or stack.
        var values = new double?[projection.CategoryLabels.Count];
        foreach (var point in series.Points) values[(int)point.X - 1] = point.Y;
        return values;
    }

    private static ISeries[] BuildLineSeries(ChartProjection projection, bool filled) =>
        projection.Series
            .Select((series, index) => new LineSeries<double?>
            {
                Name = series.Name,
                Values = AlignChartValues(projection, series),
                Fill = filled ? new SolidColorPaint(ChartColors[index % ChartColors.Length].WithAlpha(80)) : null,
                Stroke = new SolidColorPaint(ChartColors[index % ChartColors.Length], 2),
                GeometrySize = 8,
                LineSmoothness = 0.35
            })
            .Cast<ISeries>()
            .ToArray();

    private static ISeries[] BuildScatterSeries(ChartProjection projection) =>
        projection.Series
            .Select(series => new ScatterSeries<ObservablePoint>
            {
                Name = series.Name,
                Values = series.Points.Select(point => new ObservablePoint(
                    projection.UsesScatterCoordinates ? point.X : point.X - 1, point.Y)).ToArray(),
                GeometrySize = 10
            })
            .Cast<ISeries>()
            .ToArray();

    private static ISeries[] BuildBubbleSeries(ChartProjection projection)
    {
        var roles = projection.BubbleColumns!;
        return projection.Series.Select<ChartSeriesProjection, ISeries>(series =>
        {
            var points = series.Points;
            var maxRoot = Math.Sqrt(points.Max(point => point.Size!.Value));
            return new ScatterSeries<WeightedPoint>
            {
                Name = $"Size: {roles.Size}",
                Values = points.Select(point => new WeightedPoint(point.X, point.Y, Math.Sqrt(point.Size!.Value) / maxRoot)).ToArray(),
                MinGeometrySize = 10,
                GeometrySize = 36,
                Fill = new SolidColorPaint(new SKColor(64, 191, 185, 150)),
                Stroke = new SolidColorPaint(new SKColor(137, 235, 219), 1.4f),
                YToolTipLabelFormatter = hit => AtPoint(hit, points.Count, index =>
                {
                    var point = points[index];
                    return $"{point.Label}\n{roles.X}: {FormatValue(point.X)}\n{roles.Y}: {FormatValue(point.Y)}\n{roles.Size}: {FormatValue(point.Size!.Value)}";
                })
            };
        }).ToArray();
    }

    private static void LeaveBubbleRoom(Axis axis, double min, double max)
    {
        // A point's screen-sized circle extends beyond the data coordinate used by the axis bounds.
        var padding = max == min ? Math.Max(1, Math.Abs(min) * 0.05) : (max - min) * 0.45;
        if (double.IsFinite(min - padding)) axis.MinLimit = min - padding;
        if (double.IsFinite(max + padding)) axis.MaxLimit = max + padding;
    }

    private static ChartVisuals BuildHeatMap(ChartProjection projection)
    {
        var columns = projection.CategoryLabels.Count;
        var weights = new WeightedPoint[columns * projection.Series.Count];
        var cells = new ChartPointProjection?[weights.Length];
        var scale = Math.Max(Math.Abs(projection.Minimum), Math.Abs(projection.Maximum));
        var useScaledRange = !double.IsFinite(projection.Maximum - projection.Minimum);
        for (var y = 0; y < projection.Series.Count; y++)
        {
            foreach (var point in projection.Series[y].Points) cells[y * columns + (int)point.X - 1] = point;
            for (var x = 0; x < columns; x++)
            {
                var index = y * columns + x;
                // Transparent cells keep the library's measured tile spacing at one, even across all-empty rows or columns.
                var heat = cells[index] is { } point ? Normalize(point.Y) : -1;
                weights[index] = new WeightedPoint(x, y, heat);
            }
        }

        var heatSeries = new HeatSeries<WeightedPoint>
        {
            Name = projection.Minimum == projection.Maximum ? $"Constant: {FormatValue(projection.Minimum)}"
                : $"Blue {FormatValue(projection.Minimum)}  /  Amber {FormatValue(projection.Maximum)}",
            Values = weights,
            HeatMap = [LvcColor.FromArgb(0, 0, 0, 0), ForHeat(HeatLow), ForHeat(HeatMid), ForHeat(HeatHigh)],
            ColorStops = [0, 0.5, 0.75, 1],
            MinValue = -1,
            MaxValue = 1,
            PointPadding = new(1),
            YToolTipLabelFormatter = hit => AtPoint(hit, cells.Length, index => cells[index] is { } point
                ? $"{point.Label}\n{projection.Series[index / columns].Name}: {FormatValue(point.Y)}"
                : "No captured value")
        };
        return new(ChartKind.HeatMap, [heatSeries], [CellAxis(projection.CategoryLabels, false)],
            [CellAxis(projection.Series.Select(series => series.Name).ToArray(), true)]);

        double Normalize(double value) => projection.Maximum == projection.Minimum ? 0.5 : useScaledRange
            ? (value / scale - projection.Minimum / scale) / (projection.Maximum / scale - projection.Minimum / scale)
            : (value - projection.Minimum) / (projection.Maximum - projection.Minimum);

        static Axis CellAxis(IReadOnlyList<string> labels, bool invert)
        {
            var axis = CreateChartAxis(null);
            axis.Labels = labels.ToArray();
            axis.MinLimit = -0.5;
            axis.MaxLimit = labels.Count - 0.5;
            axis.UnitWidth = 1;
            axis.MinStep = 1;
            axis.ForceStepToMin = invert;
            axis.IsInverted = invert;
            axis.SeparatorsPaint = null;
            return axis;
        }
    }

    private static string AtPoint(ChartPoint hit, int count, Func<int, string> describe) =>
        hit.Context.Entity?.MetaData is { EntityIndex: var index } && (uint)index < (uint)count ? describe(index) : string.Empty;

    private static string FormatValue(double value) => value.ToString("G5", CultureInfo.InvariantCulture);

    private static LvcColor ForHeat(SKColor color) => LvcColor.FromArgb(color.Alpha, color.Red, color.Green, color.Blue);

    private static ISeries[] BuildCoordinateLineSeries(ChartProjection projection) =>
        projection.Series.Select(series => new LineSeries<ObservablePoint>
        {
            Name = series.Name,
            Values = series.Points.Select(static point => new ObservablePoint(point.X, point.Y)).ToArray(),
            Fill = null,
            GeometrySize = 8,
            LineSmoothness = 0
        }).Cast<ISeries>().ToArray();

    private static ISeries[] BuildPieSeries(ChartProjection projection, bool donut)
    {
        var primarySeries = projection.Series.FirstOrDefault();
        if (primarySeries is null)
        {
            return Array.Empty<ISeries>();
        }

        return primarySeries.Points
            .Select(point => new PieSeries<double>
            {
                Name = point.Label,
                Values = [point.Y],
                InnerRadius = donut ? 48 : 0,
                DataLabelsPosition = PolarLabelsPosition.Middle,
                DataLabelsFormatter = chartPoint => point.Label
            })
            .Cast<ISeries>()
            .ToArray();
    }
}
