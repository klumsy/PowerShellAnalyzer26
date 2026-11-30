using System.Collections;
using System.Globalization;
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

        if (TryBuildScatterProjection(samples, out var scatterProjection))
        {
            return scatterProjection;
        }

        if (TryBuildSeriesProjection(samples, out var seriesProjection))
        {
            return seriesProjection;
        }

        if (TryBuildScalarProjection(samples, out var scalarProjection))
        {
            return scalarProjection;
        }

        return Empty();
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
            false);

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

            points.Add(new ChartPointProjection(
                (i + 1).ToString(CultureInfo.InvariantCulture),
                i + 1,
                numeric,
                numeric.ToString("0.###", CultureInfo.InvariantCulture)));
        }

        if (points.Count == 0)
        {
            projection = Empty();
            return false;
        }

        projection = CreateProjection(
            "Result Chart",
            [new ChartSeriesProjection("Value", points)],
            [ChartKind.Column, ChartKind.Line, ChartKind.Area, ChartKind.Pie, ChartKind.Donut, ChartKind.Scatter],
            usesScatterCoordinates: false);
        return true;
    }

    private static bool TryBuildScatterProjection(
        IReadOnlyList<object?> values,
        out ChartProjection projection)
    {
        var points = new List<ChartPointProjection>();

        foreach (var value in values)
        {
            var properties = GetProperties(value);
            if (properties.Count == 0)
            {
                continue;
            }

            var numericProperties = properties
                .Where(static property => TryConvertNumber(property.Value, out _))
                .Take(2)
                .ToArray();

            if (numericProperties.Length != 2)
            {
                projection = Empty();
                return false;
            }

            _ = TryConvertNumber(numericProperties[0].Value, out var x);
            _ = TryConvertNumber(numericProperties[1].Value, out var y);
            var label = TryGetString(properties, "Name")
                ?? TryGetString(properties, "Label")
                ?? $"Item {points.Count + 1}";

            points.Add(new ChartPointProjection(
                label,
                x,
                y,
                y.ToString("0.###", CultureInfo.InvariantCulture)));
        }

        if (points.Count < 2)
        {
            projection = Empty();
            return false;
        }

        projection = CreateProjection(
            "Scatter Chart",
            [new ChartSeriesProjection("Values", points)],
            [ChartKind.Scatter, ChartKind.Line],
            usesScatterCoordinates: true);
        return true;
    }

    private static bool TryBuildSeriesProjection(
        IReadOnlyList<object?> values,
        out ChartProjection projection)
    {
        var rows = new List<(string Label, Dictionary<string, double> Values)>();
        var numericKeys = new List<string>();

        foreach (var value in values)
        {
            var properties = GetProperties(value);
            if (properties.Count == 0)
            {
                continue;
            }

            var numericValues = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            foreach (var property in properties)
            {
                if (TryConvertNumber(property.Value, out var numeric))
                {
                    if (ShouldSkipNumericProperty(property.Key, numericValues.Count == 0))
                    {
                        continue;
                    }

                    numericValues[property.Key] = numeric;
                    if (!numericKeys.Contains(property.Key, StringComparer.OrdinalIgnoreCase))
                    {
                        numericKeys.Add(property.Key);
                    }
                }
            }

            if (numericValues.Count == 0)
            {
                continue;
            }

            var label = TryGetString(properties, "Name")
                ?? TryGetString(properties, "Label")
                ?? TryGetString(properties, "Category")
                ?? TryGetString(properties, "ProcessName")
                ?? $"Item {rows.Count + 1}";

            rows.Add((label, numericValues));
        }

        if (rows.Count == 0 || numericKeys.Count == 0)
        {
            projection = Empty();
            return false;
        }

        var series = new List<ChartSeriesProjection>();
        foreach (var key in numericKeys.Take(4))
        {
            var points = new List<ChartPointProjection>();
            for (var i = 0; i < rows.Count; i++)
            {
                if (!rows[i].Values.TryGetValue(key, out var numeric))
                {
                    continue;
                }

                points.Add(new ChartPointProjection(
                    rows[i].Label,
                    i + 1,
                    numeric,
                    numeric.ToString("0.###", CultureInfo.InvariantCulture)));
            }

            if (points.Count > 0)
            {
                series.Add(new ChartSeriesProjection(key, points));
            }
        }

        if (series.Count == 0)
        {
            projection = Empty();
            return false;
        }

        projection = CreateProjection(
            "Result Chart",
            series,
            [ChartKind.Column, ChartKind.Line, ChartKind.Area, ChartKind.Pie, ChartKind.Donut],
            usesScatterCoordinates: false);
        return true;
    }

    private static bool ShouldSkipNumericProperty(string propertyName, bool isFirstNumericCandidate)
    {
        if (propertyName.Equals("Id", StringComparison.OrdinalIgnoreCase) && !isFirstNumericCandidate)
        {
            return true;
        }

        return false;
    }

    private static ChartProjection CreateProjection(
        string title,
        IReadOnlyList<ChartSeriesProjection> series,
        IReadOnlyList<ChartKind> supportedKinds,
        bool usesScatterCoordinates)
    {
        var allValues = series.SelectMany(static item => item.Points).Select(static point => point.Y).ToArray();
        var total = allValues.Sum();
        var maximum = allValues.Length == 0 ? 0 : allValues.Max();
        var minimum = allValues.Length == 0 ? 0 : allValues.Min();
        var average = allValues.Length == 0 ? 0 : total / allValues.Length;

        return new ChartProjection(
            title,
            series,
            supportedKinds,
            total,
            average,
            minimum,
            maximum,
            usesScatterCoordinates);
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

    private static string? GetLabel(object? value) => SensitiveOutputDisplay.GetMarker(value) ??
        (value is PSObject { BaseObject: PSCustomObject } ? PassiveLabels.DescribePassiveIdentity(value) : value?.ToString());

    private static bool TryConvertNumber(object? value, out double numericValue)
    {
        if (SensitiveOutputDisplay.GetMarker(value) is not null || value is PSObject { BaseObject: PSCustomObject })
        {
            numericValue = 0;
            return false;
        }

        switch (value)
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
                return true;
            case double doubleValue:
                numericValue = doubleValue;
                return true;
            case decimal decimalValue:
                numericValue = (double)decimalValue;
                return true;
            case null:
            case bool:
            case char:
            case string:
            case DateTime:
            case DateTimeOffset:
            case TimeSpan:
            case Guid:
            case Enum:
                numericValue = 0;
                return false;
            default:
                return double.TryParse(value.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out numericValue);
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
