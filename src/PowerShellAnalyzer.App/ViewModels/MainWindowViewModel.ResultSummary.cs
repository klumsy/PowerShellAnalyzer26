using Avalonia.Controls;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    public bool CanOpenGroupedResultSummary => SelectedRunspace is { } runspace && CanSummarizeGroupedResults(runspace);

    internal bool CanSummarizeGroupedResults(RunspaceTabViewModel runspace) => CanChartGroupedResults(runspace) && runspace.IsResultGroupingActive;

    internal ResultSummaryCapture? CaptureGroupedResultSummary(RunspaceTabViewModel runspace,
        HierarchicalTreeDataGridSource<ResultTreeNodeViewModel>? expected, ResultTreeNodeViewModel? group)
    {
        if (!CanSummarizeGroupedResults(runspace) || runspace.GroupedResultsTreeSource is not { } source ||
            expected is not null && !ReferenceEquals(expected, source)) return null;

        var roots = source.Items.Where(node => node.IsGroup).ToArray();
        string[] ancestors = [];
        if (group is not null)
        {
            if (group.GroupPath is not { } path || FindTrail(path, roots) is not { } trail || !ReferenceEquals(trail[^1], group))
                return null;
            ancestors = trail.Take(trail.Count - 1).Select(ResultSummaryDraft.Caption).ToArray();
            roots = [group];
        }
        return roots.Length == 0 ? null : new(runspace.ResultHistory.Token, roots, ancestors,
            runspace.VisibleResultColumns.ToArray(), group?.GroupItemCount ?? runspace.VisibleResultRows.Count,
            runspace.GroupedFilter?.Query, group is null ? $"All groups in {runspace.Name}" :
                string.Join(" / ", [.. ancestors, ResultSummaryDraft.Caption(group)]));
    }

    private static IReadOnlyList<ResultTreeNodeViewModel>? FindTrail(ResultGroupPath path, IEnumerable<ResultTreeNodeViewModel> roots)
    {
        if (path.Parent is null) return roots.FirstOrDefault(node => node.GroupPath == path) is { } root ? [root] : null;
        return FindTrail(path.Parent, roots) is { } trail && trail[^1].Children.FirstOrDefault(node => node.GroupPath == path) is { } group
            ? [.. trail, group] : null;
    }
}

internal sealed record ResultSummaryCapture(CancellationToken HistoryToken, ResultTreeNodeViewModel[] Roots,
    string[] Ancestors, string[] Columns, int RowCount, string? Filter, string Scope);
