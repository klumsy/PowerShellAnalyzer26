using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    internal bool CanFilterGroupedResults(RunspaceTabViewModel runspace) =>
        !_isDisposing && ReferenceEquals(SelectedRunspace, runspace) && runspace is
        {
            SelectedWorkspaceTab: RunspaceWorkspaceTab.ResultsExplorer, ShowGroupedResults: true,
            IsBusy: false, IsDebuggerStopped: false, TableProjectionRequest: null, ResultsPresentationDirty: false,
            CachedResultProjection.Rows.Count: > 0
        };

    internal async Task<bool> SetGroupedResultFilterAsync(RunspaceTabViewModel runspace, string text,
        Func<bool> ownsRequest, CancellationToken cancellationToken)
    {
        if (!CanFilterGroupedResults(runspace) || runspace.CachedResultProjection is not { } table || !ownsRequest())
        {
            return false;
        }

        var history = runspace.ResultHistory;
        var query = text.Trim();
        using var pending = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, history.Token);
        try
        {
            var filter = query.Length == 0 ? null :
                await Task.Run(() => GroupedResultFilter.Create(query, table, pending.Token), pending.Token);
            if (pending.IsCancellationRequested || !CanFilterGroupedResults(runspace) || !ownsRequest() ||
                !ReferenceEquals(runspace.ResultHistory, history) || !ReferenceEquals(runspace.CachedResultProjection, table))
            {
                return false;
            }

            if (filter is not null)
            {
                runspace.GroupedFilterExpansion ??= [];
            }
            runspace.GroupedFilter = filter;
            RefreshVisibleResultRows(runspace);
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
    private Dictionary<ResultTableRow, bool> _matched = [];
    private ResultTableProjection? _table;

    private GroupedResultFilter(string query)
    {
        Query = query;
        _terms = query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }

    internal string Query { get; }

    internal static GroupedResultFilter Create(string query, ResultTableProjection table, CancellationToken token)
    {
        var filter = new GroupedResultFilter(query);
        filter.Index(table, token);
        return filter;
    }

    internal IEnumerable<ResultTableRow> Match(ResultTableProjection table)
    {
        // Confirmed inspector edits replace individual rows; unchanged captures keep their prior match.
        Index(table, CancellationToken.None);
        return table.Rows.Where(row => _matched[row]);
    }

    private void Index(ResultTableProjection table, CancellationToken token)
    {
        if (ReferenceEquals(_table, table))
        {
            return;
        }
        var decisions = new Dictionary<ResultTableRow, bool>(table.Rows.Count);
        foreach (var row in table.Rows)
        {
            token.ThrowIfCancellationRequested();
            decisions[row] = _matched.TryGetValue(row, out var cached) ? cached :
                _terms.All(term => row.Cells.Values.Any(cell => cell.Contains(term, StringComparison.OrdinalIgnoreCase)));
        }
        _table = table;
        _matched = decisions;
    }
}
