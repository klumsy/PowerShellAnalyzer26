using System.Collections;
using System.Globalization;
using System.Management.Automation;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Application.Services;

public sealed class ChartProjectionService : IChartProjectionService
{
    public ChartProjection Project(IEnumerable<object?> values)
    {
        ArgumentNullException.ThrowIfNull(values);

        var points = new List<(string Label, double Value, string DisplayValue)>();
        var index = 1;

        foreach (var value in values)
        {
            if (TryProjectValue(value, index, out var point))
            {
                points.Add(point);
            }

            index++;
            if (points.Count == 20)
            {
                break;
            }
        }

        if (points.Count == 0)
        {
            return new ChartProjection("Result Chart", Array.Empty<ChartBarPoint>(), 0, 0, 0, 0);
        }

        var total = points.Sum(static point => point.Value);
        var maximum = points.Max(static point => point.Value);
        var minimum = points.Min(static point => point.Value);
        var average = total / points.Count;
        var bars = points
            .Select(point => new ChartBarPoint(
                point.Label,
                point.Value,
                point.DisplayValue,
                total == 0 ? 0 : (point.Value / total) * 100d))
            .ToArray();

        return new ChartProjection("Result Chart", bars, total, average, minimum, maximum);
    }

    private static bool TryProjectValue(object? value, int index, out (string Label, double Value, string DisplayValue) point)
    {
        point = default!;

        if (TryConvertNumber(value, out var numericValue))
        {
            point = (index.ToString(CultureInfo.InvariantCulture), numericValue, numericValue.ToString("0.###", CultureInfo.InvariantCulture));
            return true;
        }

        if (value is null || IsNonNumericScalar(value))
        {
            return false;
        }

        if (value is IDictionary dictionary)
        {
            foreach (DictionaryEntry entry in dictionary)
            {
                if (TryConvertNumber(entry.Value, out numericValue))
                {
                    point = (entry.Key?.ToString() ?? $"Item {index}", numericValue, numericValue.ToString("0.###", CultureInfo.InvariantCulture));
                    return true;
                }
            }
        }

        var properties = PSObject.AsPSObject(value).Properties
            .Where(static property => property is not null && property.IsGettable)
            .ToDictionary(
                property => property.Name,
                property => (object?)property.Value,
                StringComparer.OrdinalIgnoreCase);

        var label = TryGetString(properties, "Name")
            ?? TryGetString(properties, "Label")
            ?? TryGetString(properties, "Category")
            ?? $"Item {index}";

        var numericCandidate = TryGetNumber(properties, "Value")
            ?? TryGetNumber(properties, "Count")
            ?? TryGetNumber(properties, "Total")
            ?? TryGetNumber(properties, "Id")
            ?? TryGetFirstNumeric(properties);

        if (numericCandidate is null)
        {
            return false;
        }

        point = (label, numericCandidate.Value, numericCandidate.Value.ToString("0.###", CultureInfo.InvariantCulture));
        return true;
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

    private static string? TryGetString(IReadOnlyDictionary<string, object?> properties, string name)
    {
        return properties.TryGetValue(name, out var value)
            ? value?.ToString()
            : null;
    }

    private static double? TryGetNumber(IReadOnlyDictionary<string, object?> properties, string name)
    {
        return properties.TryGetValue(name, out var value) && TryConvertNumber(value, out var numericValue)
            ? numericValue
            : null;
    }

    private static double? TryGetFirstNumeric(IReadOnlyDictionary<string, object?> properties)
    {
        foreach (var property in properties)
        {
            if (TryConvertNumber(property.Value, out var numericValue))
            {
                return numericValue;
            }
        }

        return null;
    }

    private static bool TryConvertNumber(object? value, out double numericValue)
    {
        switch (value)
        {
            case null:
                numericValue = 0;
                return false;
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
            default:
                return double.TryParse(value.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out numericValue);
        }
    }
}
