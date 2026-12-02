using Avalonia.Controls;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    public bool CanOpenGroupedResultChart => SelectedRunspace is { } runspace && CanChartGroupedResults(runspace);

    internal bool CanChartGroupedResults(RunspaceTabViewModel runspace) => CanFilterGroupedResults(runspace) &&
        runspace is { VisibleResultRows.Count: > 0, GroupedResultsTreeSource: not null };

    internal ResultChartReview? CaptureGroupedResultChart(RunspaceTabViewModel runspace,
        HierarchicalTreeDataGridSource<ResultTreeNodeViewModel>? expected = null, ResultTreeNodeViewModel? group = null)
    {
        if (!CanChartGroupedResults(runspace) || runspace.GroupedResultsTreeSource is not { } source ||
            expected is not null && !ReferenceEquals(expected, source)) return null;

        var history = runspace.ResultHistory;
        var total = group?.GroupItemCount ?? runspace.VisibleResultRows.Count;
        var scope = group?.GroupPath is { } path
            ? $"Group: {ResultTableColumn.Label(path.Column)} = {group.GroupKey}"
            : "Matching grouped results";
        var columns = runspace.GetDisplayedGroupedResultColumns();
        var rows = EnumerateLeaves(group is null ? source.Items : [group]).Take(IChartProjectionService.SampleLimit).ToArray();
        return rows.Length == 0 ? null : new(runspace, source, history, rows, new(scope, total, rows, columns));

        static IEnumerable<ResultTableRow> EnumerateLeaves(IEnumerable<ResultTreeNodeViewModel> nodes)
        {
            foreach (var node in nodes)
                if (node.Row is { } row) yield return row;
                else foreach (var child in EnumerateLeaves(node.Children)) yield return child;
        }
    }

    internal async Task<bool> ApplyGroupedResultChartAsync(ResultChartReview review, ResultChartSettings settings, CancellationToken cancellationToken)
    {
        if (!IsCurrent()) return false;
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(review.History.Token, cancellationToken);
        var token = lifetime.Token;
        ChartProjection projection;
        try
        {
            projection = await Task.Run(() => _chartProjectionService.ProjectCaptured(review.Draft.Scope, review.Rows,
                settings.LabelColumn, settings.Measures), token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            return false;
        }
        if (!IsCurrent() || !projection.HasData) return false;

        var runspace = review.Runspace;
        runspace.ChartProjectionRequest = null;
        runspace.IsCapturedResultsChart = true;
        ApplyChartProjection(runspace, projection);
        runspace.ChartSummaryText = $"{review.Draft.Coverage} in captured grid order. {runspace.ChartSummaryText}";
        runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.Chart;
        return true;

        bool IsCurrent() => !cancellationToken.IsCancellationRequested && CanChartGroupedResults(review.Runspace) &&
            ReferenceEquals(review.History, review.Runspace.ResultHistory) &&
            ReferenceEquals(review.Source, review.Runspace.GroupedResultsTreeSource);
    }

    internal void RestoreAutomaticChart()
    {
        if (SelectedRunspace is not { IsCapturedResultsChart: true, SelectedWorkspaceTab: RunspaceWorkspaceTab.Chart } runspace)
            return;
        runspace.IsCapturedResultsChart = false;
        runspace.ChartPresentationDirty = true;
        PublishRichOutputPresentation(runspace, forceChart: true);
    }
}

internal sealed record ResultChartReview(RunspaceTabViewModel Runspace,
    HierarchicalTreeDataGridSource<ResultTreeNodeViewModel> Source, CancellationTokenSource History,
    ResultTableRow[] Rows, ResultChartDraft Draft);
