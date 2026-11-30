using System.Collections;
using System.Management.Automation;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Application.Services;

public sealed class ResultTableProjectionService : IResultTableProjectionService
{
    private const int MaxColumns = 24;
    private const int MaxPropertiesPerRow = 20;
    private static readonly ObjectDisplayTextService PassiveLabels = new();

    public ResultTableProjection Project(IEnumerable<object?> values) => Append(null, values);

    public ResultTableProjection Append(ResultTableProjection? previous, IEnumerable<object?> values)
    {
        ArgumentNullException.ThrowIfNull(values);

        var rows = previous is { Rows.Count: > 0 } ? new List<ResultTableRow>(previous.Rows) : [];
        var columns = rows.Count > 0 ? new List<string>(previous!.Columns) : ["Type"];

        foreach (var value in values)
        {
            Dictionary<string, string> cells;
            try
            {
                cells = BuildCells(value);
            }
            catch (Exception error)
            {
                cells = new(StringComparer.Ordinal) { ["Type"] = DescribeType(value), ["Value"] = $"<error: {error.Message}>" };
            }
            foreach (var key in cells.Keys)
            {
                if (columns.Count >= MaxColumns)
                {
                    break;
                }

                if (!columns.Contains(key, StringComparer.Ordinal))
                {
                    columns.Add(key);
                }
            }

            rows.Add(new ResultTableRow(value, cells, rows.Count));
        }

        if (columns.Count == 1)
        {
            columns.Add("Value");
        }

        return new ResultTableProjection(columns, rows);
    }

    private static Dictionary<string, string> BuildCells(object? value)
    {
        var cells = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["Type"] = DescribeType(value)
        };

        foreach (var property in DescribeProperties(value))
        {
            if (cells.Count >= MaxPropertiesPerRow + 1)
            {
                break;
            }

            cells[property.Key] = property.Value;
        }

        if (cells.Count == 1)
        {
            cells["Value"] = DescribeValue(value);
        }

        return cells;
    }

    private static IEnumerable<KeyValuePair<string, string>> DescribeProperties(object? value)
    {
        if (value is null || IsScalar(value))
        {
            yield break;
        }

        if (value is IDictionary dictionary)
        {
            foreach (DictionaryEntry entry in dictionary)
            {
                yield return new KeyValuePair<string, string>(
                    entry.Key?.ToString() ?? "(key)",
                    DescribeValue(entry.Value));
            }

            yield break;
        }

        foreach (var property in PSObject.AsPSObject(value).Properties
                     .Where(static property => property is not null)
                     .Where(static property => property.Name is not "PSComputerName" and not "RunspaceId")
                     .Take(MaxPropertiesPerRow))
        {
            string displayValue;

            try
            {
                if (!ResultPropertyReadPolicy.IsContextFree(property))
                {
                    displayValue = ResultPropertyReadPolicy.DeferredValue;
                }
                else if (property.IsGettable)
                {
                    displayValue = DescribeValue(property.Value);
                }
                else
                {
                    continue;
                }
            }
            catch (Exception exception)
            {
                displayValue = $"<error: {exception.Message}>";
            }

            yield return new KeyValuePair<string, string>(property.Name, displayValue);
        }
    }

    private static bool IsScalar(object value)
    {
        if (value is PSObject psObject)
        {
            return psObject.BaseObject is not null && IsScalar(psObject.BaseObject);
        }

        var type = value.GetType();
        return type.IsPrimitive
            || value is string
            || value is decimal
            || value is DateTime
            || value is DateTimeOffset
            || value is TimeSpan
            || value is Guid
            || value is Enum;
    }

    private static string DescribeValue(object? value)
    {
        if (value is null)
        {
            return "<null>";
        }

        if (value is string text)
        {
            return text;
        }

        if (value is IEnumerable enumerable && value is not IDictionary)
        {
            var items = new List<string>();
            foreach (var item in enumerable)
            {
                items.Add(DescribeInlineValue(item));
                if (items.Count == 5)
                {
                    break;
                }
            }

            if (items.Count > 0)
            {
                return string.Join(", ", items);
            }
        }

        return DescribeInlineValue(value);
    }

    private static string DescribeInlineValue(object? value) => value switch
    {
        PSObject { BaseObject: PSCustomObject } => PassiveLabels.DescribePassiveIdentity(value),
        PSObject wrapper => wrapper.BaseObject?.ToString() ?? "<null>",
        _ => value?.ToString() ?? "<null>"
    };

    private static string DescribeType(object? value)
    {
        if (value is null)
        {
            return "null";
        }

        if (value is PSObject psObject)
        {
            return psObject.BaseObject?.GetType().Name ?? nameof(PSObject);
        }

        return value.GetType().Name;
    }
}
