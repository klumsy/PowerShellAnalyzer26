using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    private readonly IResultsLayoutStore _resultsLayoutStore;

    public bool CanUseResultsLayout => SelectedRunspace is
        { IsRetired: false, VisibleResultColumns.Count: > 0, GroupedResultsTreeSource: not null } runspace &&
        CanFilterGroupedResults(runspace);

    internal ResultsLayoutTarget? CaptureResultsLayoutTarget() =>
        CanUseResultsLayout && SelectedRunspace is { GroupedResultsTreeSource: { } source, CachedResultProjection: { } table } runspace
            ? new(runspace, runspace.ResultHistory, source, table, runspace.CaptureResultsLayout())
            : null;

    internal bool IsCurrentResultsLayoutTarget(ResultsLayoutTarget target) => CanUseResultsLayout &&
        ReferenceEquals(SelectedRunspace, target.Runspace) && ReferenceEquals(target.Runspace.ResultHistory, target.History) &&
        ReferenceEquals(target.Runspace.GroupedResultsTreeSource, target.Source) &&
        ReferenceEquals(target.Runspace.CachedResultProjection, target.Table) &&
        target.Runspace.CaptureResultsLayout() is { } current &&
        current.Columns.SequenceEqual(target.Before.Columns) && current.GroupBy.SequenceEqual(target.Before.GroupBy) &&
        current.SortBy.SequenceEqual(target.Before.SortBy) && current.GroupOrder == target.Before.GroupOrder;

    internal Task SaveResultsLayoutAsync(string path, ResultsLayout layout, CancellationToken token) =>
        _resultsLayoutStore.WriteNewAsync(path, layout, token);

    internal Task<ResultsLayout> ReadResultsLayoutAsync(string path, CancellationToken token) =>
        _resultsLayoutStore.ReadAsync(path, token);

    internal bool TryApplyResultsLayout(ResultsLayoutTarget target, ResultsLayoutReview review)
    {
        if (!review.CanApply || !ReferenceEquals(review.Before, target.Before) || !IsCurrentResultsLayoutTarget(target)) return false;
        var runspace = target.Runspace;
        _resultPresentationSync.Add(runspace);
        try
        {
            runspace.ApplyResultsLayoutColumns(review.After.Columns);
            runspace.SetResultGroupingKeys(review.After.GroupBy);
            runspace.SetResultSort(review.After.SortBy);
            runspace.GroupOrder = review.After.GroupOrder;
        }
        finally { _resultPresentationSync.Remove(runspace); }

        RefreshVisibleResultRows(runspace);
        runspace.StatusText = StatusText = $"Applied results layout to {runspace.Name}. {review.Summary}.";
        return true;
    }
}

internal sealed record ResultsLayoutTarget(RunspaceTabViewModel Runspace, CancellationTokenSource History,
    Avalonia.Controls.HierarchicalTreeDataGridSource<ResultTreeNodeViewModel> Source, ResultTableProjection Table, ResultsLayout Before);
