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

            rows.Add(new ResultTableRow(value, cells.Display, rows.Count, cells.SortKeys, outputClass, cells.SequenceNotes));
        }

        if (columns.Count == 1)
        {
            columns.Add("Value");
        }

        return new ResultTableProjection(columns, rows);
    }

    public static string DescribeConfirmedSequenceItems(IEnumerable<object?> confirmedItems) =>
        string.Join(", ", confirmedItems.Take(5).Select(DescribeConfirmedItem));

    public static string DescribeConfirmedItem(object? value)
    {
        if (SensitiveOutputDisplay.GetMarker(value) is { } marker) return marker;
        var raw = value is PSObject wrapper ? wrapper.BaseObject : value;
        if (raw is null) return "<null>";
        if (raw is PSCustomObject) return PassiveLabels.DescribePassiveIdentity(value);
        if (IsScalar(raw)) return raw.ToString() ?? string.Empty;
        return raw switch
        {
            Array array => $"[{array.Length} items]",
            IList list when KnownClrList.GetElementType(list.GetType()) is not null => $"[{list.Count} items]",
            _ => raw.GetType().Name
        };
    }

    public static ResultTableProjection ReplaceCapturedSequencePreview(ResultTableProjection projection, object owner,
        string member, object previous, object replacement, string display) =>
        ReplaceCapturedRows(projection, owner, row => row.WithConfirmedSequence(ResultTableColumn.PropertyKey(member), previous, replacement, display));

    public static ResultTableProjection ReplaceCapturedScalar(ResultTableProjection projection, object owner,
        string member, object previous, object replacement)
    {
        if (owner is not PSObject { BaseObject: PSCustomObject } ||
            previous.GetType() != replacement.GetType() || previous is PSObject || !IsScalar(previous))
            return projection;
        // On PSCustomObject, the passive table captures stored notes and marks other ETS members deferred.
        var column = ResultTableColumn.PropertyKey(member);
        var previousDisplay = DescribeInlineValue(previous);
        var previousSortKey = ResultSortKey.CaptureTyped(previous, previousDisplay) ?? ResultSortKey.Display(previousDisplay);
        var display = DescribeInlineValue(replacement);
        return ReplaceCapturedRows(projection, owner, row => row.WithConfirmedScalar(column, previousDisplay, previousSortKey, replacement, display));
    }

    public static bool MatchesCapturedScalar(ResultTableRow row, string member, object previous)
    {
        if (row.Source is not PSObject { BaseObject: PSCustomObject } || previous is PSObject || !IsScalar(previous)) return false;
        var display = DescribeInlineValue(previous);
        return row.MatchesCapturedScalar(ResultTableColumn.PropertyKey(member), display,
            ResultSortKey.CaptureTyped(previous, display) ?? ResultSortKey.Display(display));
    }

    public static ResultTableProjection ReplaceCapturedScalars(ResultTableProjection projection, IReadOnlyList<ResultSharedPropertyChange> changes)
    {
        var byOwner = new Dictionary<object, (string Column, string PreviousDisplay, ResultSortKey Previous, object Value, string Display)>(
            ReferenceEqualityComparer.Instance);
        foreach (var change in changes)
        {
            if (change.Confirmed.RawValue is not { } value || change.Previous.GetType() != value.GetType() ||
                !IsScalar(value) || value is PSObject || change.Owner is not PSObject { BaseObject: PSCustomObject }) continue;
            var previous = DescribeInlineValue(change.Previous);
            byOwner.Add(change.Owner, (ResultTableColumn.PropertyKey(change.Confirmed.Name), previous,
                ResultSortKey.CaptureTyped(change.Previous, previous) ?? ResultSortKey.Display(previous), value, DescribeInlineValue(value)));
        }
        ResultTableRow[]? rows = null;
        for (var index = 0; index < projection.Rows.Count; index++)
        {
            var row = projection.Rows[index];
            if (row.Source is not { } owner || !byOwner.TryGetValue(owner, out var edit)) continue;
            var updated = row.WithConfirmedScalar(edit.Column, edit.PreviousDisplay, edit.Previous, edit.Value, edit.Display);
            if (!ReferenceEquals(updated, row)) (rows ??= projection.Rows.ToArray())[index] = updated;
        }
        return rows is null ? projection : projection with { Rows = rows };
    }

    private static ResultTableProjection ReplaceCapturedRows(ResultTableProjection projection, object owner,
        Func<ResultTableRow, ResultTableRow> patch)
    {
        ResultTableRow[]? rows = null;
        for (var i = 0; i < projection.Rows.Count; i++)
        {
            var row = projection.Rows[i];
            if (!ReferenceEquals(row.Source, owner))
            {
                continue;
            }
            var updated = patch(row);
            if (!ReferenceEquals(row, updated))
            {
                rows ??= projection.Rows.ToArray();
                rows[i] = updated;
            }
        }
        return rows is null ? projection : projection with { Rows = rows };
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
                    var raw = property.Value;
                    cell = CaptureValue(raw);
                    var baseValue = raw is PSObject wrapper ? wrapper.BaseObject : raw;
                    if (property.GetType() == typeof(PSNoteProperty) &&
                        (baseValue is Array array && array.GetType().IsSZArray ||
                            baseValue is IList list && KnownClrList.GetElementType(list.GetType()) is not null))
                    {
                        cell = cell with { SequenceNote = raw };
                    }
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
        if (SensitiveOutputDisplay.GetMarker(value) is { } marker)
            return new(marker, null);
        var raw = value is PSObject wrapper ? wrapper.BaseObject : value;
        var display = raw is IList list && KnownClrList.GetElementType(list.GetType()) is not null
            ? DescribeConfirmedSequenceItems(list.Cast<object?>()) : DescribeValue(value);
        return new(display, ResultSortKey.CaptureTyped(value, display));
    }

    private readonly record struct ProjectedCell(string Display, ResultSortKey? SortKey, object? SequenceNote = null);

    private sealed class RowCells(string outputClass)
    {
        public Dictionary<string, string> Display { get; } =
            new(StringComparer.Ordinal) { [ResultTableColumn.OutputClassKey] = outputClass };
        public Dictionary<string, ResultSortKey>? SortKeys { get; private set; }
        public Dictionary<string, object>? SequenceNotes { get; private set; }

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
            if (cell.SequenceNote is { } raw)
            {
                (SequenceNotes ??= new(StringComparer.Ordinal))[name] = raw;
            }
            else
            {
                SequenceNotes?.Remove(name);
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
