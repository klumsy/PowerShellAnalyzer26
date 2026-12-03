using System.Collections;
using System.Globalization;
using System.Numerics;
using System.Management.Automation;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Application.Services;

public sealed class ChartProjectionService : IChartProjectionService
{
    private static readonly ObjectDisplayTextService PassiveLabels = new();

    public ChartProjection Project(IEnumerable<object?> values)
    {
        ArgumentNullException.ThrowIfNull(values);

        var samples = values.Take(IChartProjectionService.SampleLimit).ToArray();
        if (samples.Length == 0)
        {
            return Empty();
        }

        var rows = CaptureRows(samples);
        if (rows.All(row => row.Values.Keys.All(key =>
                key.Equals("X", StringComparison.OrdinalIgnoreCase) || key.Equals("Y", StringComparison.OrdinalIgnoreCase) ||
                key.Equals("Size", StringComparison.OrdinalIgnoreCase))) && rows.Any(row => row.Values.ContainsKey("Size")))
        {
            var bubble = CreateBubbleProjection("Bubble Chart", new("X", "Y", "Size"), samples.Length,
                rows.Select(row => ReadBubblePoint(row.Label, row.OutputIndex, row.Values.GetValueOrDefault("X", double.NaN),
                    row.Values.GetValueOrDefault("Y", double.NaN), row.Values.GetValueOrDefault("Size", double.NaN))));
            if (bubble.HasData) return bubble;
        }
        if (TryBuildScatterProjection(rows, out var scatterProjection))
        {
            return scatterProjection;
        }
        if (TryBuildSeriesProjection(rows, out var seriesProjection))
        {
            return seriesProjection;
        }

        if (TryBuildScalarProjection(samples, out var scalarProjection))
        {
            return scalarProjection;
        }

        return Empty();
    }

    public ChartProjection ProjectCaptured(string title, IReadOnlyList<ResultTableRow> rows,
        string? labelColumn, IReadOnlyList<string> measureColumns, ChartBubbleColumns? bubble = null)
    {
        // Captured grid cells are already passive snapshots. Do not inspect their Source objects.
        var sample = rows.Take(IChartProjectionService.SampleLimit).ToArray();
        var labels = sample.Select(row => labelColumn is { } column && !string.IsNullOrWhiteSpace(row[column])
            ? row[column] : $"Output {row.OutputIndex + 1}").ToArray();
        if (bubble is { } roles)
        {
            if (new[] { roles.X, roles.Y, roles.Size }.Distinct(StringComparer.Ordinal).Count() != 3) return Empty();
            return CreateBubbleProjection(title,
                new(ResultTableColumn.Label(roles.X), ResultTableColumn.Label(roles.Y), ResultTableColumn.Label(roles.Size)),
                sample.Length, sample.Select((row, index) => ReadBubblePoint(labels[index], row.OutputIndex,
                    row.GetCapturedChartNumber(roles.X), row.GetCapturedChartNumber(roles.Y), row.GetCapturedChartNumber(roles.Size))));
        }
        var series = new List<ChartSeriesProjection>();
        foreach (var column in measureColumns.Distinct(StringComparer.Ordinal).Take(4))
        {
            var points = new List<ChartPointProjection>();
            for (var index = 0; index < sample.Length; index++)
                if (sample[index].GetCapturedChartNumber(column) is { } value)
                    points.Add(CreatePoint(labels[index], index + 1, value, sample[index].OutputIndex));
            if (points.Count != 0)
                series.Add(new(ResultTableColumn.Label(column), points));
        }

        return series.Count == 0 ? Empty() : CreateProjection(title, series, CategoricalKinds(series),
            usesScatterCoordinates: false) with { CategoryLabels = labels };
    }

    private static ChartProjection Empty() =>
        new(
            "Result Chart",
            Array.Empty<ChartSeriesProjection>(),
            Array.Empty<ChartKind>(),
            0,
            0,
            0,
            0,
            false,
            []);

    private static bool TryBuildScalarProjection(
        IReadOnlyList<object?> values,
        out ChartProjection projection)
    {
        var points = new List<ChartPointProjection>();

        for (var i = 0; i < values.Count; i++)
        {
            if (!TryConvertNumber(values[i], out var numeric))
            {
                continue;
            }

            points.Add(CreatePoint((i + 1).ToString(CultureInfo.InvariantCulture), i + 1, numeric, i));
        }

        if (points.Count == 0)
        {
            projection = Empty();
            return false;
        }

        ChartSeriesProjection[] series = [new("Value", points)];
        projection = CreateProjection("Result Chart", series, CategoricalKinds(series), usesScatterCoordinates: false);
        return true;
    }

    private static bool TryBuildScatterProjection(
        IReadOnlyList<NumericRow> rows,
        out ChartProjection projection)
    {
        // Two measured properties are normally two series, not implicit X/Y.
        if (rows.Count == 0 || rows.Any(row => row.Values.Count != 2 ||
            !row.Values.ContainsKey("X") || !row.Values.ContainsKey("Y")))
        {
            projection = Empty();
            return false;
        }

        projection = CreateProjection(
            "Scatter Chart",
            [new ChartSeriesProjection("Y", rows.Select(row => CreatePoint(row.Label, row.Values["X"], row.Values["Y"], row.OutputIndex)).ToArray())],
            [ChartKind.Scatter, ChartKind.Line],
            usesScatterCoordinates: true);
        return true;
    }

    private static IReadOnlyList<NumericRow> CaptureRows(IReadOnlyList<object?> values)
    {
        var rows = new List<NumericRow>();

        for (var index = 0; index < values.Count; index++)
        {
            var properties = GetProperties(values[index]);
            if (properties.Count == 0)
            {
                continue;
            }

            var numericValues = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            foreach (var property in properties)
            {
                if (TryConvertNumber(property.Value, out var numeric))
                {
                    numericValues[property.Key] = numeric;
                }
            }

            if (numericValues.Count == 0)
            {
                continue;
            }
            // Identifiers do not become measurements merely because they were emitted first.
            if (numericValues.Count > 1) numericValues.Remove("Id");

            var label = TryGetString(properties, "Name")
                ?? TryGetString(properties, "Label")
                ?? TryGetString(properties, "Category")
                ?? TryGetString(properties, "ProcessName")
                ?? properties.Values.OfType<string>().FirstOrDefault(text => !string.IsNullOrWhiteSpace(text))
                ?? $"Item {rows.Count + 1}";

            rows.Add(new(label, numericValues, index));
        }
        return rows;
    }

    private static bool TryBuildSeriesProjection(IReadOnlyList<NumericRow> rows, out ChartProjection projection)
    {
        if (rows.Count == 0)
        {
            projection = Empty();
            return false;
        }

        var series = new List<ChartSeriesProjection>();
        var numericKeys = rows.SelectMany(row => row.Values.Keys).Distinct(StringComparer.OrdinalIgnoreCase).Take(4);
        foreach (var key in numericKeys)
        {
            var points = new List<ChartPointProjection>();
            for (var i = 0; i < rows.Count; i++)
            {
                if (!rows[i].Values.TryGetValue(key, out var numeric))
                {
                    continue;
                }

                points.Add(CreatePoint(rows[i].Label, i + 1, numeric, rows[i].OutputIndex));
            }

            if (points.Count > 0)
            {
                series.Add(new ChartSeriesProjection(key, points));
            }
        }

        projection = CreateProjection(
            "Result Chart",
            series,
            CategoricalKinds(series),
            usesScatterCoordinates: false);
        return true;
    }

    private static IReadOnlyList<ChartKind> CategoricalKinds(IReadOnlyList<ChartSeriesProjection> series)
    {
        var kinds = new List<ChartKind> { ChartKind.Column, ChartKind.Bar };
        if (series.Count > 1)
        {
            kinds.AddRange([ChartKind.StackedColumn, ChartKind.StackedBar]);
        }
        kinds.AddRange([ChartKind.Line, ChartKind.Area, ChartKind.Scatter, ChartKind.HeatMap]);
        if (series is [var single] && single.Points.All(point => point.Y >= 0) && single.Points.Any(point => point.Y > 0))
        {
            kinds.AddRange([ChartKind.Pie, ChartKind.Donut]);
        }
        return kinds;
    }

    private static ChartPointProjection CreatePoint(string label, double x, double y, int outputIndex) =>
        new(label, x, y, y.ToString("0.###", CultureInfo.InvariantCulture), outputIndex);

    private static ChartPointProjection? ReadBubblePoint(string label, int index, double? x, double? y, double? size) =>
        x is { } xValue && y is { } yValue && size is > 0 and { } weight &&
        double.IsFinite(xValue) && double.IsFinite(yValue) && double.IsFinite(weight)
            ? CreatePoint(label, xValue, yValue, index) with { Size = weight } : null;

    private static ChartProjection CreateBubbleProjection(string title, ChartBubbleColumns roles, int sampled,
        IEnumerable<ChartPointProjection?> candidates)
    {
        var points = candidates.OfType<ChartPointProjection>().ToArray();
        return points.Length == 0 ? Empty() : CreateProjection(title, [new(roles.Y, points)],
            [ChartKind.Bubble, ChartKind.Scatter, ChartKind.Line], usesScatterCoordinates: true) with
        {
            BubbleColumns = roles,
            OmittedBubbleRows = sampled - points.Length
        };
    }

    private sealed record NumericRow(string Label, Dictionary<string, double> Values, int OutputIndex);

    private static ChartProjection CreateProjection(
        string title,
        IReadOnlyList<ChartSeriesProjection> series,
        IReadOnlyList<ChartKind> supportedKinds,
        bool usesScatterCoordinates)
    {
        var points = series.SelectMany(static item => item.Points).ToArray();
        var allValues = points.Select(static point => point.Y).ToArray();
        var total = allValues.Sum();
        var maximum = allValues.Length == 0 ? 0 : allValues.Max();
        var minimum = allValues.Length == 0 ? 0 : allValues.Min();
        var average = allValues.Length == 0 ? 0 : total / allValues.Length;

        string[] labels = usesScatterCoordinates || points.Length == 0 ? [] : new string[(int)points.Max(point => point.X)];
        Array.Fill(labels, string.Empty);
        if (!usesScatterCoordinates)
        {
            foreach (var point in points) labels[(int)point.X - 1] = point.Label;
        }
        return new ChartProjection(
            title,
            series,
            supportedKinds,
            total,
            average,
            minimum,
            maximum,
            usesScatterCoordinates,
            labels);
    }

    private static Dictionary<string, object?> GetProperties(object? value)
    {
        if (value is null || SensitiveOutputDisplay.GetMarker(value) is not null)
        {
            return [];
        }

        var raw = value is PSObject wrapper ? wrapper.BaseObject : value;
        if (raw is IDictionary dictionary)
        {
            var map = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
            foreach (DictionaryEntry entry in dictionary)
            {
                map[GetLabel(entry.Key) ?? string.Empty] = entry.Value;
            }

            return map;
        }

        if (TryConvertNumber(value, out _) || IsNonNumericScalar(raw))
        {
            return [];
        }

        // Chart discovery runs without a runspace and must not evaluate script properties.
        var properties = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        foreach (var property in PSObject.AsPSObject(value).Properties)
        {
            if (property is null || !ResultPropertyReadPolicy.IsContextFree(property) || !property.IsGettable)
            {
                continue;
            }

            try
            {
                properties[property.Name] = property.Value;
            }
            catch (GetValueException)
            {
                // An unreadable property should not prevent charting the rest of the object.
            }
        }

        return properties;
    }

    private static string? TryGetString(IReadOnlyDictionary<string, object?> properties, string name)
    {
        return properties.TryGetValue(name, out var value)
            ? GetLabel(value)
            : null;
    }

    private static string? GetLabel(object? value) => value is null ? null : PassiveLabels.DescribePassiveIdentity(value);

    private static bool TryConvertNumber(object? value, out double numericValue)
    {
        if (SensitiveOutputDisplay.GetMarker(value) is not null || value is PSObject { BaseObject: PSCustomObject })
        {
            numericValue = 0;
            return false;
        }

        switch (value is PSObject wrapper ? wrapper.BaseObject : value)
        {
            case byte byteValue:
                numericValue = byteValue;
                return true;
            case sbyte sbyteValue:
                numericValue = sbyteValue;
                return true;
            case short shortValue:
                numericValue = shortValue;
                return true;
            case ushort ushortValue:
                numericValue = ushortValue;
                return true;
            case int intValue:
                numericValue = intValue;
                return true;
            case uint uintValue:
                numericValue = uintValue;
                return true;
            case long longValue:
                numericValue = longValue;
                return true;
            case ulong ulongValue:
                numericValue = ulongValue;
                return true;
            case float floatValue:
                numericValue = floatValue;
                return float.IsFinite(floatValue);
            case double doubleValue:
                numericValue = doubleValue;
                return double.IsFinite(doubleValue);
            case decimal decimalValue:
                numericValue = (double)decimalValue;
                return true;
            case BigInteger integer:
                numericValue = (double)integer;
                return double.IsFinite(numericValue);
            default:
                numericValue = 0;
                return false;
        }
    }

    private static bool IsNonNumericScalar(object value)
    {
        return value is string
            || value is bool
            || value is char
            || value is DateTime
            || value is DateTimeOffset
            || value is TimeSpan
            || value is Guid
            || value is Enum;
    }
}
