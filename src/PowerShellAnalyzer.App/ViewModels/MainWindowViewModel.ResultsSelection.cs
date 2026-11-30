using System.ComponentModel;
using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Controls.Models.TreeDataGrid;
using Avalonia.Threading;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    private static readonly TimeSpan RichOutputCadence = TimeSpan.FromMilliseconds(90);

    private void QueueRichOutputPresentation(RunspaceTabViewModel runspace)
    {
        runspace.ResultsPresentationDirty = true;
        runspace.ChartPresentationDirty |= Math.Min(runspace.ResultRows.Count, IChartProjectionService.SampleLimit) !=
            runspace.ChartSampleCountScheduled;

        ScheduleRichOutputPresentation(runspace);
    }

    private void ScheduleRichOutputPresentation(RunspaceTabViewModel runspace)
    {
        if (runspace.RichOutputRefreshTimer is not null || _isDisposing)
        {
            return;
        }

        var remaining = runspace.LastRichOutputPresentationAt == 0
            ? TimeSpan.Zero
            : RichOutputCadence - Stopwatch.GetElapsedTime(runspace.LastRichOutputPresentationAt);
        if (remaining <= TimeSpan.Zero)
        {
            PublishRichOutputPresentation(runspace);
        }
        else
        {
            // Unlike the console/progress stream, these views consume the accumulated result history.
            runspace.RichOutputRefreshTimer = DispatcherTimer.RunOnce(
                () => PublishRichOutputPresentation(runspace), remaining, DispatcherPriority.Background);
        }
    }

    private void PublishRichOutputPresentation(RunspaceTabViewModel runspace, bool forceChart = false)
    {
        CancelRichOutputTimer(runspace);
        if (_isDisposing)
        {
            return;
        }

        if (runspace.ResultsPresentationDirty)
        {
            StartResultProjection(runspace);
        }

        runspace.ChartRefreshRequested |= forceChart;
        if (runspace.ChartPresentationDirty &&
            (runspace.ChartRefreshRequested ||
             (ReferenceEquals(SelectedRunspace, runspace) && runspace.SelectedWorkspaceTab == RunspaceWorkspaceTab.Chart)))
        {
            StartChartProjection(runspace);
        }
    }

    private void StartResultProjection(RunspaceTabViewModel runspace)
    {
        if (runspace.TableProjectionRequest is not null)
        {
            return;
        }

        var prior = runspace.CachedResultProjection;
        var tableStart = prior?.Rows.Count ?? 0;
        var hierarchyStart = runspace.HierarchicalResultRoots.Count;
        var start = Math.Min(tableStart, hierarchyStart);
        var values = runspace.ResultRows.Skip(start).ToArray();
        var end = start + values.Length;
        var lifetime = runspace.ResultHistory.Token;
        var request = runspace.TableProjectionRequest = new object();
        runspace.LastRichOutputPresentationAt = Stopwatch.GetTimestamp();
        runspace.ResultsPresentationDirty = false;
        _ = ProjectAsync();

        async Task ProjectAsync()
        {
            ResultTableProjection? table = null;
            HierarchicalResultNodeViewModel[]? roots = null;
            string? failure = null;
            try
            {
                (table, roots) = await Task.Run(() =>
                {
                    var next = _resultTableProjectionService.Append(prior, values.Skip(tableStart - start));
                    lifetime.ThrowIfCancellationRequested();
                    var nodes = new HierarchicalResultNodeViewModel[end - hierarchyStart];
                    for (var i = 0; i < nodes.Length; i++)
                    {
                        lifetime.ThrowIfCancellationRequested();
                        var index = hierarchyStart + i;
                        nodes[i] = ResultHierarchyProjection.Project(index, values[index - start]);
                    }
                    return (next, nodes);
                }, lifetime).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (lifetime.IsCancellationRequested)
            {
                return;
            }
            catch (Exception error)
            {
                failure = error.Message;
            }

            if (_isDisposing || lifetime.IsCancellationRequested)
            {
                return;
            }

            await _uiDispatcher.InvokeAsync(() =>
            {
                if (_isDisposing || !ReferenceEquals(runspace.TableProjectionRequest, request))
                {
                    return;
                }

                runspace.TableProjectionRequest = null;
                if (table is not null && roots is not null)
                {
                    runspace.CachedResultProjection = table;
                    runspace.HierarchicalResultRoots.AddRange(roots);
                    RefreshVisibleResultRows(runspace);
                }
                else if (failure is not null)
                {
                    runspace.ResultSummaryText = $"Could not project result rows: {failure}";
                }

                if (runspace.ResultsPresentationDirty)
                {
                    ScheduleRichOutputPresentation(runspace);
                }
            }, DispatcherPriority.Background);
        }
    }

    private void StartChartProjection(RunspaceTabViewModel runspace)
    {
        if (runspace.ChartProjectionRequest is not null)
        {
            return;
        }

        var values = runspace.ResultRows.Take(IChartProjectionService.SampleLimit).ToArray();
        var lifetime = runspace.ResultHistory.Token;
        var request = runspace.ChartProjectionRequest = new object();
        runspace.ChartSampleCountScheduled = values.Length;
        runspace.ChartPresentationDirty = false;
        runspace.ChartRefreshRequested = false;
        _ = ProjectAsync();

        async Task ProjectAsync()
        {
            ChartProjection? chart = null;
            string? failure = null;
            try
            {
                chart = await Task.Run(() => _chartProjectionService.Project(values), lifetime).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (lifetime.IsCancellationRequested)
            {
                return;
            }
            catch (Exception error)
            {
                failure = error.Message;
            }

            if (_isDisposing || lifetime.IsCancellationRequested)
            {
                return;
            }

            await _uiDispatcher.InvokeAsync(() =>
            {
                if (_isDisposing || !ReferenceEquals(runspace.ChartProjectionRequest, request))
                {
                    return;
                }

                runspace.ChartProjectionRequest = null;
                if (chart is not null)
                {
                    ApplyChartProjection(runspace, chart);
                }
                else if (failure is not null)
                {
                    runspace.ChartSummaryText = $"Could not project chart data: {failure}";
                }

                if (runspace.ChartPresentationDirty)
                {
                    ScheduleRichOutputPresentation(runspace);
                }
            }, DispatcherPriority.Background);
        }
    }

    private void InvalidateOutputData(RunspaceTabViewModel runspace)
    {
        runspace.TableProjectionRequest = null;
        runspace.ChartProjectionRequest = null;
        runspace.ChartPresentationDirty = true;
        runspace.CachedResultProjection = null;
        QueueRichOutputPresentation(runspace);
    }

    private void LoadHierarchyBranch(RunspaceTabViewModel runspace, HierarchicalResultNodeViewModel node)
    {
        if (_isDisposing || node.TakeLoader() is not { } readBranch)
        {
            return;
        }

        var lifetime = runspace.ResultHistory.Token;
        _ = LoadAsync();

        async Task LoadAsync()
        {
            var children = await ReadHierarchyPageAsync(readBranch, lifetime).ConfigureAwait(false);
            if (_isDisposing || lifetime.IsCancellationRequested || children is null)
            {
                return;
            }

            await _uiDispatcher.InvokeAsync(() =>
            {
                if (!_isDisposing && !lifetime.IsCancellationRequested)
                {
                    node.CompleteLoading(children);
                }
            }, DispatcherPriority.Background);
        }
    }

    internal async Task<HierarchicalResultNodeViewModel?> LoadNextHierarchyPageAsync(
        RunspaceTabViewModel runspace, IndexPath path, HierarchicalResultNodeViewModel continuation)
    {
        if (_isDisposing || !ReferenceEquals(SelectedRunspace, runspace) || !runspace.ShowHierarchicalResults || path.Count < 2 ||
            runspace.HierarchicalResultsTreeSource is not { } source ||
            !source.TryGetModelAt(path[..^1], out var parent) ||
            !ReferenceEquals(parent.Children.LastOrDefault(), continuation) || parent.Children.Count - 1 != path[^1] ||
            continuation.TakeNextPage() is not { } read)
        {
            return null;
        }

        var lifetime = runspace.ResultHistory.Token;
        var page = await ReadHierarchyPageAsync(read, lifetime).ConfigureAwait(false);
        if (_isDisposing || lifetime.IsCancellationRequested || page is null)
        {
            return null;
        }

        HierarchicalResultNodeViewModel? successor = null;
        await _uiDispatcher.InvokeAsync(() =>
        {
            if (_isDisposing || lifetime.IsCancellationRequested || !ReferenceEquals(runspace.HierarchicalResultsTreeSource, source) ||
                !source.TryGetModelAt(path[..^1], out var currentParent) || !ReferenceEquals(currentParent, parent) ||
                !ReferenceEquals(parent.Children.LastOrDefault(), continuation))
            {
                return;
            }

            var selection = source.RowSelection!;
            var reveal = ReferenceEquals(SelectedRunspace, runspace) && runspace.ShowHierarchicalResults &&
                ReferenceEquals(selection.SelectedItem, continuation);
            parent.AppendPage(continuation, page);
            if (reveal && page.FirstOrDefault() is { IsPlaceholder: false, IsContinuation: false } first &&
                source.Rows.ModelIndexToRowIndex(path) >= 0)
            {
                selection.SelectedIndex = path;
                successor = first;
            }
        }, DispatcherPriority.Background);
        return successor;
    }

    private static async Task<IReadOnlyList<HierarchicalResultNodeViewModel>?> ReadHierarchyPageAsync(
        Func<CancellationToken, IReadOnlyList<HierarchicalResultNodeViewModel>> read, CancellationToken lifetime)
    {
        try
        {
            return await Task.Run(() => read(lifetime), lifetime).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested)
        {
            return null;
        }
        catch (Exception error)
        {
            return [new("Unavailable", string.Empty, error.Message, isPlaceholder: true)];
        }
    }

    private static void CancelRichOutputTimer(RunspaceTabViewModel runspace)
    {
        runspace.RichOutputRefreshTimer?.Dispose();
        runspace.RichOutputRefreshTimer = null;
    }

    private void ClearResultPresentation(RunspaceTabViewModel runspace)
    {
        CancelRichOutputTimer(runspace);
        RetireResultHistory(runspace);
        runspace.ResultHistory = new CancellationTokenSource();
        runspace.TableProjectionRequest = null;
        runspace.ChartProjectionRequest = null;
        runspace.ChartRefreshRequested = false;
        runspace.ChartSampleCountScheduled = 0;
        runspace.ResultsPresentationDirty = false;
        runspace.ChartPresentationDirty = false;
        runspace.CachedResultProjection = null;
        runspace.LastRichOutputPresentationAt = 0;
        _resultPresentationSync.Add(runspace);
        try
        {
            runspace.RememberGroupedResultColumnWidths();
            // Sort preferences belong to the runspace; row identities belong to this result history.
            runspace.GroupedResultsTreeSource = null;
            runspace.HierarchicalResultRoots.Clear();
            runspace.RenderedResultGrouping = null;
            runspace.ResultRows.Clear();
            runspace.VisibleResultRows.Clear();
            runspace.VisibleResultColumns.Clear();
            runspace.ResultGroups.Clear();
        }
        finally
        {
            _resultPresentationSync.Remove(runspace);
        }

        ApplyActiveResultSelection(runspace, inspect: false);
    }

    private static void RetireResultHistory(RunspaceTabViewModel runspace)
    {
        runspace.ResultHistory.Cancel();
        runspace.ResultHistory.Dispose();
    }

    internal void SetGroupedResultColumnVisible(RunspaceTabViewModel runspace, string name, bool visible)
    {
        if (CanChangeGroupedColumns(runspace) && runspace.SetGroupedResultColumnVisible(name, visible))
        {
            RefreshGroupedResultColumns(runspace);
        }
    }

    internal void ShowAllGroupedResultColumns(RunspaceTabViewModel runspace)
    {
        if (CanChangeGroupedColumns(runspace) && runspace.ShowAllGroupedResultColumns())
        {
            RefreshGroupedResultColumns(runspace);
        }
    }

    private bool CanChangeGroupedColumns(RunspaceTabViewModel runspace) =>
        ReferenceEquals(SelectedRunspace, runspace) && runspace.SelectedWorkspaceTab == RunspaceWorkspaceTab.ResultsExplorer &&
        runspace.ShowGroupedResults && runspace.VisibleResultRows.Count > 0;

    private void RefreshGroupedResultColumns(RunspaceTabViewModel runspace)
    {
        RefreshGroupedResultsTree(runspace, runspace.VisibleResultRows);
        ApplyActiveResultSelection(runspace, inspect: false);
    }

    private void RefreshGroupedResultsTree(RunspaceTabViewModel runspace, IReadOnlyList<ResultTableRow> sortedRows)
    {
        var prior = runspace.GroupedResultsTreeSource;
        var priorSelection = prior?.RowSelection?.SelectedItem;
        var selectedRow = priorSelection?.Row;
        var sameGrouping = runspace.RenderedResultGrouping == runspace.SelectedResultGrouping;
        var expandedKeys = sameGrouping && prior is not null &&
            runspace.SelectedResultGrouping != RunspaceTabViewModel.NoResultGrouping
            ? prior.Rows.OfType<HierarchicalRow<ResultTreeNodeViewModel>>()
                .Where(row => row.Model.IsGroup && row.IsExpanded)
                .Select(row => row.Model.GroupKey).ToHashSet(StringComparer.Ordinal)
            : null;
        var displayed = runspace.GetDisplayedGroupedResultColumns();
        var nodes = BuildResultTreeNodes(runspace, sortedRows, displayed.FirstOrDefault() ?? "Result").ToArray();
        runspace.RememberGroupedResultColumnWidths();
        var source = CreateResultsTreeSource(displayed, nodes);
        var sortByColumn = runspace.ActiveResultSort.ToDictionary(key => key.Column, StringComparer.Ordinal);
        foreach (var column in source.Columns)
        {
            if (column.Header is string name && sortByColumn.TryGetValue(name, out var key))
            {
                column.SortDirection = key.Descending ? ListSortDirection.Descending : ListSortDirection.Ascending;
            }
        }
        runspace.RestoreGroupedResultColumnWidths(source.Columns);
        var selectedPath = default(IndexPath);

        for (var i = 0; i < nodes.Length; i++)
        {
            var node = nodes[i];
            if (!node.IsGroup)
            {
                if (selectedRow is not null && ReferenceEquals(node.Row, selectedRow))
                {
                    selectedPath = new IndexPath(i);
                }
                continue;
            }

            if (expandedKeys?.Contains(node.GroupKey) == true)
            {
                source.Expand(i);
            }

            if (selectedRow is not null)
            {
                for (var j = 0; j < node.Children.Count; j++)
                {
                    if (ReferenceEquals(node.Children[j].Row, selectedRow))
                    {
                        source.Expand(i);
                        selectedPath = new IndexPath(i, j);
                        break;
                    }
                }
            }
            else if (sameGrouping && priorSelection?.GroupKey == node.GroupKey)
            {
                selectedPath = new IndexPath(i);
            }
        }

        if (selectedPath.Count > 0)
        {
            source.RowSelection!.SelectedIndex = selectedPath;
        }

        TrackResultSelection(runspace, source, ResultExplorerMode.Grouped);
        runspace.RenderedResultGrouping = runspace.SelectedResultGrouping;
        runspace.GroupedResultsTreeSource = source;
    }

    private void TrackResultSelection<T>(
        RunspaceTabViewModel runspace, HierarchicalTreeDataGridSource<T> source, ResultExplorerMode mode) where T : class
    {
        bool IsCurrent() => runspace.SelectedResultExplorerMode == mode &&
            !_resultPresentationSync.Contains(runspace) &&
            (mode == ResultExplorerMode.Grouped
                ? ReferenceEquals(source, runspace.GroupedResultsTreeSource)
                : ReferenceEquals(source, runspace.HierarchicalResultsTreeSource));

        var selection = source.RowSelection!;
        selection.SelectionChanged += (_, _) =>
        {
            if (IsCurrent())
            {
                ApplyActiveResultSelection(runspace, inspect: true);
            }
        };
        source.RowCollapsed += (_, args) =>
        {
            var path = args.Row.ModelIndexPath;
            if (IsCurrent() && path.IsAncestorOf(selection.SelectedIndex))
            {
                selection.SelectedIndex = path;
            }
        };
    }

    private void ApplyActiveResultSelection(RunspaceTabViewModel runspace, bool inspect)
    {
        if (runspace.IsHierarchicalResultsMode)
        {
            var node = runspace.HierarchicalResultsTreeSource?.RowSelection?.SelectedItem;
            runspace.SelectedResultGroup = null;
            runspace.SelectedResultRow = null;
            runspace.SelectedHierarchicalResultNode = node;
            if (inspect && !runspace.IsDebuggerStopped && node?.RawValue is { } value)
            {
                EnsureInspectorTarget(runspace, value, "Results hierarchy", node.Name, select: true);
            }
        }
        else
        {
            var source = runspace.GroupedResultsTreeSource;
            var selection = source?.RowSelection;
            var node = selection?.SelectedItem;
            var group = node is { IsGroup: true } ? node : null;
            if (selection?.SelectedIndex is { Count: > 1 } index &&
                source!.TryGetModelAt(new IndexPath(index[0]), out var parent))
            {
                group = parent;
            }

            runspace.SelectedHierarchicalResultNode = null;
            runspace.SelectedResultGroup = group is null ? null : runspace.ResultGroups.FirstOrDefault(
                item => string.Equals(item.Name, group.GroupKey, StringComparison.Ordinal));
            runspace.SelectedResultRow = node?.Row;
            if (inspect && !runspace.IsDebuggerStopped && node?.Row?.Source is { } value)
            {
                EnsureInspectorTarget(runspace, value, "Results grid", "Selected result row", select: true);
            }
        }

        UpdateResultPresentationSummary(runspace);
    }
}
