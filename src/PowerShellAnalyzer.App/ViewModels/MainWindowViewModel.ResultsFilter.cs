using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    internal bool CanFilterGroupedResults(RunspaceTabViewModel runspace) =>
        !_isDisposing && ReferenceEquals(SelectedRunspace, runspace) && runspace is
        {
            SelectedWorkspaceTab: RunspaceWorkspaceTab.ResultsExplorer, ShowGroupedResults: true,
            IsBusy: false, IsDebuggerStopped: false, TableProjectionRequest: null, ResultsPresentationDirty: false, IsGroupedResultsUpdating: false,
            CachedResultProjection.Rows.Count: > 0
        };

    internal Task<bool> SetGroupedResultFilterAsync(RunspaceTabViewModel runspace, string text,
        Func<bool> ownsRequest, CancellationToken cancellationToken, bool clearColumns = false) =>
        SetGroupedResultFilterAsync(runspace, text, clearColumns ? [] : runspace.GroupedFilter?.Columns ?? [],
            ownsRequest, cancellationToken);

    internal async Task<bool> SetGroupedResultFilterAsync(RunspaceTabViewModel runspace, string text,
        IReadOnlyList<ResultColumnPredicate> columns, Func<bool> ownsRequest, CancellationToken cancellationToken)
    {
        if (!CanFilterGroupedResults(runspace) || runspace.CachedResultProjection is not { } table || !ownsRequest())
        {
            return false;
        }

        var history = runspace.ResultHistory;
        var query = text.Trim();
        var current = CaptureGroupedLayout(runspace, table, runspace.GroupedFilter);
        using var pending = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, history.Token);
        try
        {
            var (filter, layout) = await Task.Run(() =>
            {
                var next = query.Length == 0 && columns.Count == 0 ? null :
                    GroupedResultFilter.Create(query, table, pending.Token, columns);
                return (next, _groupedResultLayout.Build(current with { Filter = next }, pending.Token));
            }, pending.Token);
            if (pending.IsCancellationRequested || !CanFilterGroupedResults(runspace) || !ownsRequest() ||
                !ReferenceEquals(runspace.ResultHistory, history) || !ReferenceEquals(runspace.CachedResultProjection, table) ||
                !IsCurrentGroupedArrangement(runspace, current))
            {
                return false;
            }

            if (filter is not null)
            {
                runspace.GroupedFilterExpansion ??= [];
            }
            runspace.GroupedFilter = filter;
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
    }
}

internal sealed class GroupedResultFilter
{
    private readonly string[] _terms;
    private readonly Dictionary<ResultTableRow, bool> _matched;

    private GroupedResultFilter(string query, ResultTableProjection table, CancellationToken token,
        IReadOnlyList<ResultColumnPredicate> columns)
    {
        Query = query;
        Columns = Array.AsReadOnly(columns.ToArray());
        _terms = query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        _matched = new(table.Rows.Count);
        foreach (var row in table.Rows)
        {
            token.ThrowIfCancellationRequested();
            _matched[row] = Includes(row);
        }
    }

    internal string Query { get; }
    internal IReadOnlyList<ResultColumnPredicate> Columns { get; }

    internal static GroupedResultFilter Create(string query, ResultTableProjection table, CancellationToken token,
        IReadOnlyList<ResultColumnPredicate>? columns = null) => new(query, table, token, columns ?? []);

    internal IEnumerable<ResultTableRow> Match(ResultTableProjection table, CancellationToken token = default)
    {
        // Confirmed inspector edits replace individual rows; unchanged captures keep their prior match.
        foreach (var row in table.Rows)
        {
            token.ThrowIfCancellationRequested();
            if (_matched.TryGetValue(row, out var cached) ? cached : Includes(row)) yield return row;
        }
    }

    private bool Includes(ResultTableRow row) =>
        Columns.All(column => column.Includes(row)) &&
        _terms.All(term => row.Cells.Values.Any(cell => cell.Contains(term, StringComparison.OrdinalIgnoreCase)));
}
