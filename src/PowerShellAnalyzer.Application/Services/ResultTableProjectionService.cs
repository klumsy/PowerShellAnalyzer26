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
        var columns = rows.Count > 0 ? new List<string>(previous!.Columns) : [ResultTableColumn.OutputClassKey];

        foreach (var value in values)
        {
            var outputClass = value is PSObject wrapper ? wrapper.BaseObject?.GetType() ?? typeof(PSObject) : value?.GetType();
            RowCells cells;
            try
            {
                cells = BuildCells(value, outputClass?.Name ?? "null");
            }
            catch (Exception error)
            {
                cells = new RowCells(outputClass?.Name ?? "null");
                cells.Set("Value", new($"<error: {error.Message}>", ResultSortKey.ReadError));
            }
            foreach (var key in cells.Display.Keys)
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

            rows.Add(new ResultTableRow(value, cells.Display, rows.Count, cells.SortKeys, outputClass));
        }

        if (columns.Count == 1)
        {
            columns.Add("Value");
        }

        return new ResultTableProjection(columns, rows);
    }

    private static RowCells BuildCells(object? value, string outputClass)
    {
        var cells = new RowCells(outputClass);

        foreach (var property in DescribeProperties(value))
        {
            if (cells.Display.Count >= MaxPropertiesPerRow + 1)
            {
                break;
            }

            cells.Set(ResultTableColumn.PropertyKey(property.Key), property.Value);
        }

        if (cells.Display.Count == 1)
        {
            cells.Set("Value", CaptureValue(value));
        }

        return cells;
    }

    private static IEnumerable<KeyValuePair<string, ProjectedCell>> DescribeProperties(object? value)
    {
        if (value is null || SensitiveOutputDisplay.GetMarker(value) is not null || IsScalar(value))
        {
            yield break;
        }

        if (value is IDictionary dictionary)
        {
            foreach (DictionaryEntry entry in dictionary)
            {
                yield return new KeyValuePair<string, ProjectedCell>(
                    SensitiveOutputDisplay.GetMarker(entry.Key) ?? entry.Key?.ToString() ?? "(key)",
                    CaptureValue(entry.Value));
            }

            yield break;
        }

        foreach (var property in PSObject.AsPSObject(value).Properties
                     .Where(static property => property is not null)
                     .Where(static property => property.Name is not "PSComputerName" and not "RunspaceId")
                     .Take(MaxPropertiesPerRow))
        {
            ProjectedCell cell;

            try
            {
                if (!ResultPropertyReadPolicy.IsContextFree(property))
                {
                    cell = new(ResultPropertyReadPolicy.DeferredValue, ResultSortKey.Deferred);
                }
                else if (property.IsGettable)
                {
                    cell = CaptureValue(property.Value);
                }
                else
                {
                    continue;
                }
            }
            catch (Exception exception)
            {
                cell = new($"<error: {exception.Message}>", ResultSortKey.ReadError);
            }

            yield return new KeyValuePair<string, ProjectedCell>(property.Name, cell);
        }
    }

    private static ProjectedCell CaptureValue(object? value)
    {
        var display = DescribeValue(value);
        return new(display, ResultSortKey.CaptureTyped(value, display));
    }

    private readonly record struct ProjectedCell(string Display, ResultSortKey? SortKey);

    private sealed class RowCells(string outputClass)
    {
        public Dictionary<string, string> Display { get; } =
            new(StringComparer.Ordinal) { [ResultTableColumn.OutputClassKey] = outputClass };
        public Dictionary<string, ResultSortKey>? SortKeys { get; private set; }

        public void Set(string name, ProjectedCell cell)
        {
            Display[name] = cell.Display;
            if (cell.SortKey is { } key)
            {
                (SortKeys ??= new(StringComparer.Ordinal))[name] = key;
            }
            else
            {
                SortKeys?.Remove(name);
            }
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

    private static string DescribeInlineValue(object? value) => SensitiveOutputDisplay.GetMarker(value) ?? (value switch
    {
        PSObject { BaseObject: PSCustomObject } => PassiveLabels.DescribePassiveIdentity(value),
        PSObject wrapper => wrapper.BaseObject?.ToString() ?? "<null>",
        _ => value?.ToString() ?? "<null>"
    });

}
