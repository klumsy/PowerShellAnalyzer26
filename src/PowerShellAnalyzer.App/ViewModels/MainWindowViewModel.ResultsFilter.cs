using System.Runtime.CompilerServices;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    internal bool CanFilterGroupedResults(RunspaceTabViewModel runspace) =>
        CanEditGroupedResultFilter(runspace) && runspace.CachedResultProjection is { Rows.Count: > 0 };

    internal bool CanEditGroupedResultFilter(RunspaceTabViewModel runspace) =>
        !_isDisposing && ReferenceEquals(SelectedRunspace, runspace) && runspace is
        {
            IsRetired: false, SelectedWorkspaceTab: RunspaceWorkspaceTab.ResultsExplorer, ShowGroupedResults: true,
            IsBusy: false, IsDebuggerStopped: false, TableProjectionRequest: null, ResultsPresentationDirty: false, IsGroupedResultsUpdating: false
        } && (runspace.CachedResultProjection is { Rows.Count: > 0 } || runspace.HasGroupedResultFilter && runspace.ResultRows.Count == 0);

    internal Task<bool> SetGroupedResultFilterAsync(RunspaceTabViewModel runspace, string text,
        Func<bool> ownsRequest, CancellationToken cancellationToken, bool clearColumns = false, bool? keep = null) =>
        SetGroupedResultFilterAsync(runspace, text, clearColumns ? [] : runspace.GroupedFilter?.Columns ?? [],
            ownsRequest, cancellationToken, keep);

    internal async Task<bool> SetGroupedResultFilterAsync(RunspaceTabViewModel runspace, string text,
        IReadOnlyList<ResultColumnPredicate> columns, Func<bool> ownsRequest, CancellationToken cancellationToken, bool? keep = null)
    {
        if (!CanEditGroupedResultFilter(runspace) || !ownsRequest())
        {
            return false;
        }

        var history = runspace.ResultHistory;
        var query = text.Trim();
        var shouldKeep = keep ?? runspace.KeepGroupedResultFilter;
        if (runspace.CachedResultProjection is not { Rows.Count: > 0 } table)
        {
            if (cancellationToken.IsCancellationRequested) return false;
            var filter = CreateFilter(table: null, cancellationToken);
            PublishFilter(filter);
            if (filter is null) runspace.GroupedFilterExpansion = null;
            UpdateResultPresentationSummary(runspace);
            return true;
        }

        var current = CaptureGroupedLayout(runspace, table, runspace.GroupedFilter);
        using var pending = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, history.Token);
        try
        {
            var (filter, layout) = await Task.Run(() =>
            {
                var next = CreateFilter(table, pending.Token);
                return (next, _groupedResultLayout.Build(current with { Filter = next }, pending.Token));
            }, pending.Token);
            if (pending.IsCancellationRequested || !CanFilterGroupedResults(runspace) || !ownsRequest() ||
                !ReferenceEquals(runspace.ResultHistory, history) || !ReferenceEquals(runspace.CachedResultProjection, table) ||
                !IsCurrentGroupedArrangement(runspace, current))
            {
                return false;
            }

            PublishFilter(filter);
            ApplyGroupedLayout(runspace, table, layout);
            if (filter is null)
            {
                runspace.GroupedFilterExpansion = null;
            }
            return true;
        }
        catch (OperationCanceledException) when (pending.IsCancellationRequested)
        {
            return false;
        }

        GroupedResultFilter? CreateFilter(ResultTableProjection? table, CancellationToken token) =>
            query.Length == 0 && columns.Count == 0 ? null : GroupedResultFilter.Create(query, table, token, columns);

        void PublishFilter(GroupedResultFilter? filter)
        {
            runspace.KeepGroupedResultFilter = filter is not null && shouldKeep;
            if (filter is not null) runspace.GroupedFilterExpansion ??= [];
            runspace.GroupedFilter = filter;
        }
    }
}

internal sealed class GroupedResultFilter
{
    private readonly string[] _terms;
    private readonly ConditionalWeakTable<ResultTableRow, MatchDecision> _matched = new();
    private readonly ConditionalWeakTable<ResultTableRow, MatchDecision>.CreateValueCallback _evaluate;
    private sealed record MatchDecision(bool Includes)
    {
        internal static readonly MatchDecision Yes = new(true);
        internal static readonly MatchDecision No = new(false);
    }

    private GroupedResultFilter(string query, IReadOnlyList<ResultColumnPredicate> columns, string[] terms)
    {
        Query = query;
        Columns = columns;
        _terms = terms;
        _evaluate = row => Includes(row) ? MatchDecision.Yes : MatchDecision.No;
    }

    internal string Query { get; }
    internal IReadOnlyList<ResultColumnPredicate> Columns { get; }
    internal bool HasPreparedMatches { get; private set; }

    internal GroupedResultFilter ForNextCapture() => new(Query, Columns, _terms);

    internal static GroupedResultFilter Create(string query, ResultTableProjection? table, CancellationToken token,
        IReadOnlyList<ResultColumnPredicate>? columns = null)
    {
        var filter = new GroupedResultFilter(query, Array.AsReadOnly(columns?.ToArray() ?? []),
            query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        if (table is not null)
        {
            foreach (var _ in filter.Match(table, token)) { }
            filter.HasPreparedMatches = true;
        }
        return filter;
    }

    internal IEnumerable<ResultTableRow> Match(ResultTableProjection table, CancellationToken token = default)
    {
        // Confirmed inspector edits replace individual rows; unchanged captures keep their prior match.
        foreach (var row in table.Rows)
        {
            token.ThrowIfCancellationRequested();
            if (_matched.GetValue(row, _evaluate).Includes) yield return row;
        }
    }

    private bool Includes(ResultTableRow row) =>
        Columns.All(column => column.Includes(row)) &&
        _terms.All(term => row.Cells.Values.Any(cell => cell.Contains(term, StringComparison.OrdinalIgnoreCase)));
}
