using Avalonia.Controls;
using Avalonia.Controls.Models.TreeDataGrid;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.Views;

public partial class RunspaceWorkspaceView
{
    private void CancelResultCellFilter()
    {
        _resultCellFilterRequest?.Cancel();
        _resultCellFilterRequest = null;
    }

    private void AddResultCellFilterActions(ContextMenu menu, RunspaceTabViewModel runspace, ResultTableRow row,
        (int Index, IColumn Column, string Text) cell, Func<bool> isMenuCurrent)
    {
        if (_viewModel is not { } owner || !owner.CanFilterGroupedResults(runspace) || cell.Column.Tag is not string column ||
            runspace.CachedResultProjection is not { } table || !table.Columns.Contains(column, StringComparer.Ordinal) ||
            ResultsTreeGrid.Source is not { } source) return;

        var history = runspace.ResultHistory;
        var original = runspace.GroupedFilter;
        var rules = original?.Columns ?? [];
        var existing = rules.FirstOrDefault(rule => rule.Column == column);
        var key = ResultFacetKey.Read(row, column);
        var filter = new MenuItem { Header = "Filter This Column" };
        ToolTip.SetTip(filter, $"{ResultTableColumn.Label(column)} / {key.Kind}");
        Add("Keep Only This Value", () => ResultColumnPredicate.Keep(column, key));
        Add("Exclude This Value", () => ResultColumnPredicate.Exclude(column, key, existing));
        if (existing is not null) Add("Clear This Column Filter", () => null);
        menu.Items.Add(filter);

        bool OwnsCell() => ReferenceEquals(_viewModel, owner) && ReferenceEquals(_trackedRunspace, runspace) &&
            owner.CanFilterGroupedResults(runspace) && ReferenceEquals(runspace.ResultHistory, history) &&
            ReferenceEquals(runspace.CachedResultProjection, table) && ReferenceEquals(runspace.GroupedFilter, original) &&
            ReferenceEquals(ResultsTreeGrid.Source, source) && cell.Index < source.Columns.Count &&
            ReferenceEquals(source.Columns[cell.Index], cell.Column);

        void Add(string header, Func<ResultColumnPredicate?> makeRule)
        {
            var item = new MenuItem { Header = header, StaysOpenOnClick = true };
            item.Click += async (_, _) =>
            {
                var current = isMenuCurrent();
                menu.Close();
                if (!current || !OwnsCell()) return;

                var next = rules.Where(rule => rule.Column != column).ToList();
                if (makeRule() is { } rule) next.Add(rule);
                _resultCellFilterRequest?.Cancel();
                using var request = new CancellationTokenSource();
                _resultCellFilterRequest = request;
                try
                {
                    await owner.SetGroupedResultFilterAsync(runspace, original?.Query ?? string.Empty, next,
                        () => ReferenceEquals(_resultCellFilterRequest, request) && OwnsCell(), request.Token);
                }
                finally
                {
                    if (ReferenceEquals(_resultCellFilterRequest, request)) _resultCellFilterRequest = null;
                }
            };
            filter.Items.Add(item);
        }
    }
}
