using System.Collections.Frozen;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Application.Services;

namespace PowerShellAnalyzer.App.ViewModels;

internal readonly record struct ResultFacetKey(bool IsMissing, ResultGroupingKey Value)
{
    internal static ResultFacetKey Read(ResultTableRow row, string column) =>
        new(!row.Cells.ContainsKey(column), row.GetGroupingKey(column));

    internal string Kind => IsMissing ? "Missing" : Value.Kind switch
    {
        ResultGroupingKind.Blank => "Blank",
        ResultGroupingKind.Deferred => "Deferred",
        ResultGroupingKind.ReadError => "Read failed",
        _ => Value.KindLabel
    };

    internal string Format(string captured) => IsMissing ? "(no property)" : Value.Kind switch
    {
        ResultGroupingKind.Blank => "(blank)",
        ResultGroupingKind.Deferred => "(not read)",
        ResultGroupingKind.ReadError => "(unavailable)",
        _ => captured
    };
}

internal sealed record ResultColumnPredicate
{
    internal ResultColumnPredicate(string column, FrozenSet<ResultFacetKey> allowed) => (Column, Allowed) = (column, allowed);
    internal ResultColumnPredicate(string column, ResultColumnRange range) => (Column, Range) = (column, range);

    internal string Column { get; }
    internal FrozenSet<ResultFacetKey>? Allowed { get; }
    internal ResultColumnRange? Range { get; }

    internal bool Includes(ResultTableRow row) => Range is { } range ? range.Includes(row, Column) :
        Allowed!.Contains(ResultFacetKey.Read(row, Column));

    internal bool EquivalentTo(ResultColumnPredicate other) => Range is not null ? Range == other.Range :
        other.Allowed is { } choices && Allowed!.SetEquals(choices);
}

internal sealed record ResultColumnFacet(bool IsComplete, IReadOnlyList<ResultColumnFacet.Value> Values, bool HasNumbers, bool HasDates)
{
    internal const int DistinctLimit = 512;

    internal static ResultColumnFacet Read(ResultTableProjection table, string column, CancellationToken token)
    {
        var buckets = new Dictionary<ResultFacetKey, (ResultTableRow First, int Count)>();
        var complete = true;
        var hasNumbers = false;
        var hasDates = false;
        foreach (var row in table.Rows)
        {
            token.ThrowIfCancellationRequested();
            var kind = row.GetCapturedRangeKind(column);
            hasNumbers |= kind == ResultRangeKind.Number;
            hasDates |= kind == ResultRangeKind.Date;
            if (!complete) continue;
            var key = ResultFacetKey.Read(row, column);
            if (buckets.TryGetValue(key, out var old))
                buckets[key] = (old.First, old.Count + 1);
            else if (buckets.Count == DistinctLimit)
            {
                complete = false;
                buckets.Clear();
            }
            else
                buckets.Add(key, (row, 1));
        }

        var values = buckets.OrderBy(item => item.Value.First, ResultTableSorting.ByColumn(new(column, Descending: false)))
            .ThenBy(item => item.Value.First.OutputIndex)
            .Select(item => new Value(item.Key, Display(item.Key.Format(item.Value.First[column])), item.Value.Count)).ToArray();
        return new(complete, Array.AsReadOnly(values), hasNumbers, hasDates);
    }

    private static string Display(string value)
    {
        const int limit = 256;
        if (value.Length > limit)
        {
            var end = char.IsHighSurrogate(value[limit - 4]) ? limit - 4 : limit - 3;
            value = value[..end] + "...";
        }
        return value.Replace("\r", "\\r", StringComparison.Ordinal).Replace("\n", "\\n", StringComparison.Ordinal);
    }

    internal sealed record Value(ResultFacetKey Key, string Display, int Count);
}
