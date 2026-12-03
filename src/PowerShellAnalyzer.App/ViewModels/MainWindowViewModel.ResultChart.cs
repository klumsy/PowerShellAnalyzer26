using Avalonia.Controls;
using LiveChartsCore;
using PowerShellAnalyzer.App.Models;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    public bool CanOpenGroupedResultChart => SelectedRunspace is { } runspace && CanChartGroupedResults(runspace);

    internal bool CanChartGroupedResults(RunspaceTabViewModel runspace) => CanFilterGroupedResults(runspace) &&
        runspace is { VisibleResultRows.Count: > 0, GroupedResultsTreeSource: not null };

    internal ResultChartReview? CaptureGroupedResultChart(RunspaceTabViewModel runspace,
        HierarchicalTreeDataGridSource<ResultTreeNodeViewModel>? expected = null, ResultTreeNodeViewModel? group = null,
        IReadOnlyList<ResultTableRow>? selectedRows = null)
    {
        if (!CanChartGroupedResults(runspace) || runspace.GroupedResultsTreeSource is not { } source ||
            expected is not null && !ReferenceEquals(expected, source)) return null;

        var history = runspace.ResultHistory;
        var total = selectedRows?.Count ?? group?.GroupItemCount ?? runspace.VisibleResultRows.Count;
        var scope = selectedRows is not null ? "Selected results" : group?.GroupPath is { } path
            ? $"Group: {ResultTableColumn.Label(path.Column)} = {group.GroupKey}" : "Matching grouped results";
        var columns = runspace.GetDisplayedGroupedResultColumns();
        var rows = (selectedRows ?? EnumerateLeaves(group is null ? source.Items : [group])).Take(IChartProjectionService.SampleLimit).ToArray();
        return rows.Length == 0 ? null : new(runspace, source, history, rows, new(scope, total, rows, columns, selectedRows is not null));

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
                settings.LabelColumn, settings.Measures, settings.Bubble), token);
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
        if (settings.Bubble is not null) runspace.SelectedChartType = nameof(ChartKind.Bubble);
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

    internal static ChartDataRow? ResolveChartPoint(RunspaceTabViewModel runspace, ISeries series, int entityIndex)
    {
        if (entityIndex < 0 || runspace.CurrentChartProjection is not { } projection) return null;
        var seriesIndex = Array.FindIndex(runspace.ChartSeries.ToArray(), item => ReferenceEquals(item, series));
        if (seriesIndex < 0) return null;
        var kind = ChartVisualFactory.SelectKind(projection, runspace.SelectedChartType);
        if (kind is ChartKind.Pie or ChartKind.Donut)
            return entityIndex == 0 && seriesIndex < runspace.ChartDataRows.Count ? runspace.ChartDataRows[seriesIndex] : null;
        if (kind == ChartKind.HeatMap)
        {
            var width = projection.CategoryLabels.Count;
            if (seriesIndex != 0 || width == 0) return null;
            seriesIndex = entityIndex / width;
            entityIndex %= width;
        }
        if (seriesIndex >= projection.Series.Count) return null;

        var points = projection.Series[seriesIndex].Points;
        // Bar and categorical line series retain empty slots; coordinate series contain only their plotted points.
        var pointIndex = projection.UsesScatterCoordinates || kind == ChartKind.Scatter
            ? entityIndex : Enumerable.Range(0, points.Count).FirstOrDefault(i => points[i].X == entityIndex + 1, -1);
        if ((uint)pointIndex >= (uint)points.Count) return null;
        var rowIndex = projection.Series.Take(seriesIndex).Sum(item => item.Points.Count) + pointIndex;
        return rowIndex < runspace.ChartDataRows.Count ? runspace.ChartDataRows[rowIndex] : null;
    }

    internal bool TryGetChartSource(RunspaceTabViewModel runspace, ChartDataRow? row, out int outputIndex)
    {
        outputIndex = -1;
        if (_isDisposing || !ReferenceEquals(runspace, SelectedRunspace) || runspace.SelectedWorkspaceTab != RunspaceWorkspaceTab.Chart ||
            runspace.IsDebuggerStopped || !ReferenceEquals(runspace.ChartDataHistory, runspace.ResultHistory) ||
            runspace.ResultHistory.IsCancellationRequested ||
            row?.OutputIndex is not int index || index < 0 || index >= runspace.ResultRows.Count ||
            runspace.ResultRows[index] is null || !runspace.ChartDataRows.Any(candidate => ReferenceEquals(candidate, row)))
            return false;
        outputIndex = index;
        return true;
    }

    internal bool InspectChartSource(RunspaceTabViewModel runspace, ChartDataRow? row)
    {
        if (!TryGetChartSource(runspace, row, out var index)) return false;
        if (runspace.IsInspectorSelectionLocked)
        {
            StatusText = "Unlock Properties to inspect a different chart source.";
            return false;
        }

        EnsureInspectorTarget(runspace, runspace.ResultRows[index]!, "Chart", $"Output {index + 1}", select: true);
        if (!TryGetChartSource(runspace, row, out _)) return false;
        if (runspace.IsPropertiesDockedInOutput)
            runspace.IsOutputPropertiesVisibilityRequested = true;
        else
        {
            runspace.SelectInspectorDebugger(false, propertiesInOutput: false);
            IsPropertyPaneVisible = true;
        }
        StatusText = $"Inspecting output {index + 1} from Chart.";
        return true;
    }
}

internal sealed record ResultChartReview(RunspaceTabViewModel Runspace,
    HierarchicalTreeDataGridSource<ResultTreeNodeViewModel> Source, CancellationTokenSource History,
    ResultTableRow[] Rows, ResultChartDraft Draft);
