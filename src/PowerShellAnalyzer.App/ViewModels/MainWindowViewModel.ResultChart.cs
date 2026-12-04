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
        if (group is not null && (group.GroupPath is not { } groupPath ||
            !_publishedGroupedLayouts.TryGetValue(source, out var published) ||
            !published.Layout.GroupPaths.TryGetValue(groupPath, out var location) || !ReferenceEquals(location.Node, group)))
            return null;
        var total = selectedRows?.Count ?? group?.GroupItemCount ?? runspace.VisibleResultRows.Count;
        if (total == 0) return null;
        var scope = selectedRows is not null ? "Selected results" : group?.GroupPath is { } path
            ? $"Group: {ResultTableColumn.Label(path.Column)} = {group.GroupKey}" : "Matching grouped results";
        var columns = runspace.GetDisplayedGroupedResultColumns();
        var indexedRows = selectedRows ?? (!runspace.IsResultGroupingActive && group is null ? runspace.VisibleResultRows : null);
        var roots = indexedRows is null
            ? group is null ? source.Items as IReadOnlyList<ResultTreeNodeViewModel> ?? source.Items.ToArray() : group.Children
            : null;
        var draft = new ResultChartDraft(scope, total, columns, ReadWindow, isSelection: selectedRows is not null);
        return draft.Sample.Count == 0 ? null : new(runspace, source, history, draft);

        ResultTableRow[] ReadWindow(int start)
        {
            if (indexedRows is not null)
            {
                var page = new ResultTableRow[Math.Min(IChartProjectionService.SampleLimit, indexedRows.Count - start)];
                for (var i = 0; i < page.Length; i++) page[i] = indexedRows[start + i];
                return page;
            }
            var rows = new List<ResultTableRow>(IChartProjectionService.SampleLimit);
            ReadChartLeaves(roots!, ref start, rows);
            return rows.ToArray();
        }
    }

    private static void ReadChartLeaves(IReadOnlyList<ResultTreeNodeViewModel> nodes, ref int skip, List<ResultTableRow> rows)
    {
        if (nodes.Count == 0) return;
        if (nodes[0].Row is not null)
        {
            // Published siblings at the leaf level are already indexed, including collapsed groups.
            var end = Math.Min(nodes.Count, skip + IChartProjectionService.SampleLimit - rows.Count);
            for (var index = skip; index < end; index++) rows.Add(nodes[index].Row!);
            skip = Math.Max(0, skip - nodes.Count);
            return;
        }
        foreach (var node in nodes)
        {
            if (rows.Count == IChartProjectionService.SampleLimit) return;
            if (node.GroupItemCount is int count && skip >= count) skip -= count;
            else ReadChartLeaves(node.Children, ref skip, rows);
        }
    }

    internal async Task<bool> ApplyGroupedResultChartAsync(ResultChartReview review, ResultChartSettings settings, CancellationToken cancellationToken)
    {
        if (!IsCurrent() || settings.WindowOffset != review.Draft.WindowOffset || !review.Draft.HasValidMeasures) return false;
        var rows = review.Draft.Sample;
        var coverage = review.Draft.Coverage;
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(review.History.Token, cancellationToken);
        var token = lifetime.Token;
        ChartProjection projection;
        try
        {
            projection = await Task.Run(() => _chartProjectionService.ProjectCaptured(review.Draft.Scope, rows,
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
        runspace.ChartSummaryText = $"{coverage} in captured grid order. {runspace.ChartSummaryText}";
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

        EnsureInspectorTarget(runspace, runspace.ResultRows[index]!, "Chart", $"Output {index + 1}", select: true,
            resultSource: runspace.CaptureInspectorResultSource(index));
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
    ResultChartDraft Draft);
