using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Application.Services;

public static class ResultTableSorting
{
    private static readonly IComparer<ResultSortKey> Ascending = Comparer<ResultSortKey>.Create(
        (left, right) => ResultSortKey.Compare(left, right, descending: false));
    private static readonly IComparer<ResultSortKey> Descending = Comparer<ResultSortKey>.Create(
        (left, right) => ResultSortKey.Compare(left, right, descending: true));

    public static IComparer<ResultTableRow> ByColumn(ResultSortCriterion criterion) =>
        Comparer<ResultTableRow>.Create((left, right) =>
            ResultSortKey.Compare(left.GetSortKey(criterion.Column), right.GetSortKey(criterion.Column), criterion.Descending));

    public static IEnumerable<ResultTableRow> Sort(IEnumerable<ResultTableRow> rows, string? column, bool descending) =>
        string.IsNullOrWhiteSpace(column) ? rows : Sort(rows, [new ResultSortCriterion(column, descending)]);

    public static IEnumerable<ResultTableRow> Sort(
        IEnumerable<ResultTableRow> rows, IReadOnlyList<ResultSortCriterion> criteria)
    {
        IOrderedEnumerable<ResultTableRow>? ordered = null;
        foreach (var criterion in criteria)
        {
            var comparer = criterion.Descending ? Descending : Ascending;
            ordered = ordered is null
                ? rows.OrderBy(row => row.GetSortKey(criterion.Column), comparer)
                : ordered.ThenBy(row => row.GetSortKey(criterion.Column), comparer);
        }

        return ordered?.ThenBy(row => row.OutputIndex) ?? rows;
    }
}
