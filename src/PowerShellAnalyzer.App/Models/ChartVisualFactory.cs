using LiveChartsCore;
using LiveChartsCore.Defaults;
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
    internal static ChartKind SelectKind(ChartProjection projection, string name) =>
        Enum.TryParse<ChartKind>(name, true, out var kind) && projection.SupportedKinds.Contains(kind)
            ? kind : projection.SupportedKinds.FirstOrDefault();

    internal static ChartVisuals Build(ChartProjection projection, ChartKind kind)
    {
        if (!projection.HasData) return new(kind, [], [], []);
        var series = kind switch
        {
            ChartKind.Line when projection.UsesScatterCoordinates => BuildCoordinateLineSeries(projection),
            ChartKind.Line => BuildLineSeries(projection, filled: false),
            ChartKind.Area => BuildLineSeries(projection, filled: true),
            ChartKind.Pie => BuildPieSeries(projection, donut: false),
            ChartKind.Donut => BuildPieSeries(projection, donut: true),
            ChartKind.Scatter => BuildScatterSeries(projection),
            _ => BuildBarSeries(projection, kind)
        };
        if (kind is ChartKind.Pie or ChartKind.Donut) return new(kind, series, [], []);

        var value = CreateChartAxis(projection.UsesScatterCoordinates ? "Y" : "Value");
        if (kind is ChartKind.Bar or ChartKind.StackedBar or ChartKind.Column or ChartKind.StackedColumn)
        {
            var points = projection.Series.SelectMany(item => item.Points);
            if (points.All(point => point.Y >= 0)) value.MinLimit = 0;
            else if (points.All(point => point.Y <= 0)) value.MaxLimit = 0;
        }
        if (projection.UsesScatterCoordinates) return new(kind, series, [CreateChartAxis("X")], [value]);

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
