using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Application.Services;

public static class ResultTableSorting
{
    private static readonly IComparer<ResultSortKey> Ascending = Comparer<ResultSortKey>.Create(
        (left, right) => ResultSortKey.Compare(left, right, descending: false));
    private static readonly IComparer<ResultSortKey> Descending = Comparer<ResultSortKey>.Create(
        (left, right) => ResultSortKey.Compare(left, right, descending: true));

    public static IEnumerable<ResultTableRow> Sort(IEnumerable<ResultTableRow> rows, string? column, bool descending) =>
        string.IsNullOrWhiteSpace(column) ? rows : rows
            .OrderBy(row => row.GetSortKey(column), descending ? Descending : Ascending)
            .ThenBy(row => row.OutputIndex);
}
