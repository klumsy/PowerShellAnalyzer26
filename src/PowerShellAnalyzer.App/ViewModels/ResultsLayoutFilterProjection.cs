using System.Collections.Frozen;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

internal static class ResultsLayoutFilterProjection
{
    internal static ResultsLayoutFilter? Capture(GroupedResultFilter? filter, bool keep, CancellationToken token)
    {
        if (filter is null || filter.Query.Length > ResultsLayoutFilter.QueryLimit || filter.Columns.Count > ResultsLayout.ColumnLimit)
            return null;
        var rules = new List<ResultsLayoutFilterRule>(filter.Columns.Count);
        foreach (var rule in filter.Columns)
        {
            token.ThrowIfCancellationRequested();
            var allowed = rule.Allowed is { } choices ? CaptureChoices(choices, token) : null;
            var excluded = rule.Excluded.Count > 0 ? CaptureChoices(rule.Excluded, token) : null;
            if (rule.Allowed is not null && allowed is null || rule.Excluded.Count > 0 && excluded is null) return null;
            rules.Add(new(rule.Column)
            {
                Keep = allowed,
                Exclude = excluded,
                Range = rule.Range is { } range ? new(range.Kind, range.Lower, range.Upper) : null
            });
        }
        return new(filter.Query, rules.AsReadOnly(), keep);
    }

    internal static GroupedResultFilter Restore(ResultsLayoutFilter filter, CancellationToken token) =>
        GroupedResultFilter.Create(filter.Query.Trim(), table: null, token,
            filter.Rules.Select(rule => rule.Keep is { } keep
                ? new ResultColumnPredicate(rule.Column, RestoreChoices(keep, token))
                : new ResultColumnPredicate(rule.Column, rule.Range?.Decode(), RestoreChoices(rule.Exclude ?? [], token))).ToArray());

    private static ResultsLayoutFilterValue[]? CaptureChoices(FrozenSet<ResultFacetKey> keys, CancellationToken token)
    {
        if (keys.Count > ResultsLayoutFilter.ChoiceLimit) return null;
        var values = new List<ResultsLayoutFilterValue>(keys.Count);
        foreach (var key in keys)
        {
            token.ThrowIfCancellationRequested();
            if (ResultsLayoutFilterValue.Capture(key.IsMissing, key.Value) is not { } value || value.Decode() is null) return null;
            values.Add(value);
        }
        return values.OrderBy(value => value.Kind).ThenBy(value => value.CaptionKind)
            .ThenBy(value => value.Data, StringComparer.Ordinal).ToArray();
    }

    private static FrozenSet<ResultFacetKey> RestoreChoices(IReadOnlyList<ResultsLayoutFilterValue> choices, CancellationToken token) =>
        choices.Select(choice =>
        {
            token.ThrowIfCancellationRequested();
            var (missing, key) = choice.Decode() ?? throw new InvalidDataException("Invalid saved filter choice.");
            return new ResultFacetKey(missing, key);
        }).ToFrozenSet();
}
