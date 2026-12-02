using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using Avalonia.Controls;
using Avalonia.Controls.Models.TreeDataGrid;
using Avalonia.Threading;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    private static readonly TimeSpan RichOutputCadence = TimeSpan.FromMilliseconds(90);
    private readonly ConditionalWeakTable<CancellationTokenSource,
        ConditionalWeakTable<object, PublishedHierarchyObject>> _publishedHierarchyObjects = new();
    private readonly ConditionalWeakTable<CancellationTokenSource, PendingHierarchyPages> _pendingHierarchyPages = new();
    private readonly ConditionalWeakTable<object, List<ResultHierarchyArrayEdit>> _pendingTableArrayEdits = new();
    private readonly ConditionalWeakTable<HierarchicalTreeDataGridSource<ResultTreeNodeViewModel>,
        Dictionary<int, IndexPath>> _groupedOutputPaths = new();

    private sealed class PublishedHierarchyObject
    {
        public List<HierarchicalResultNodeViewModel> Captions { get; } = [];
        public Dictionary<string, List<HierarchicalResultNodeViewModel>> Notes { get; } = new(StringComparer.Ordinal);
    }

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
        if (!runspace.IsCapturedResultsChart && runspace.ChartPresentationDirty &&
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
        var history = runspace.ResultHistory;
        var lifetime = history.Token;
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
                    if (_pendingTableArrayEdits.TryGetValue(request, out var edits))
                    {
                        foreach (var edit in edits)
                        {
                            table = edit.ApplyToTable(table);
                        }
                        _pendingTableArrayEdits.Remove(request);
                    }
                    runspace.CachedResultProjection = table;
                    TrackHierarchyCaptions(history, roots);
                    runspace.HierarchicalResultRoots.AddRange(roots);
                    runspace.NotifyHierarchyFindChanged();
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

    private void TrackHierarchyCaptions(CancellationTokenSource history, IReadOnlyList<HierarchicalResultNodeViewModel> nodes)
    {
        foreach (var node in nodes)
        {
            if (node is { HasPassiveObjectCaption: true, RawValue: { } owner })
            {
                _publishedHierarchyObjects.GetOrCreateValue(history).GetOrCreateValue(owner).Captions.Add(node);
            }
        }
    }

    private void TrackHierarchyPage(CancellationTokenSource history, HierarchicalResultNodeViewModel parent,
        IReadOnlyList<HierarchicalResultNodeViewModel> page)
    {
        if (history.IsCancellationRequested || parent.RawValue is not { } owner)
        {
            return;
        }

        TrackHierarchyCaptions(history, page);
        foreach (var child in page)
        {
            if (child.CapturedScalarNoteType is null && !child.IsCapturedArrayNote && !child.IsCapturedDictionaryNote)
            {
                continue;
            }

            // Index published leaves as their pages arrive; refresh need not traverse the result tree.
            var members = _publishedHierarchyObjects.GetOrCreateValue(history).GetOrCreateValue(owner).Notes;
            if (!members.TryGetValue(child.Name, out var leaves))
            {
                members.Add(child.Name, leaves = []);
            }
            leaves.Add(child);
        }
    }

    private void RefreshHierarchyAfterNoteEdit(RunspaceTabViewModel runspace, CancellationTokenSource history,
        InspectorTargetViewModel target, ObjectInspectionSnapshot? before, ObjectInspectionEntry confirmed, string? caption)
    {
        if (!IsCurrent() || confirmed is not { RawValue: { } value, ValueType: { } type } ||
            ResultHierarchyProjection.GetScalarType(value) != type)
        {
            return;
        }

        if (_pendingHierarchyPages.TryGetValue(history, out var pending))
        {
            pending.RecordEdit(target.RawValue, before, confirmed, caption);
        }

        if (caption is not null)
        {
            target.RefreshPassiveIdentity(caption);
            if (IsCurrent() && ReferenceEquals(runspace.SelectedInspectorTarget, target))
            {
                runspace.InspectorSourceDetailText = target.DetailText;
            }
        }

        if (!_publishedHierarchyObjects.TryGetValue(history, out var owners) || !owners.TryGetValue(target.RawValue, out var published))
        {
            return;
        }

        if (caption is not null)
        {
            foreach (var node in published.Captions)
            {
                if (!IsCurrent())
                {
                    return;
                }
                node.RefreshContents(caption);
            }
        }

        if (published.Notes.TryGetValue(confirmed.Name, out var leaves))
        {
            foreach (var leaf in leaves)
            {
                if (!IsCurrent())
                {
                    return;
                }
                if (leaf.CapturedScalarNoteType == type)
                {
                    leaf.RefreshCapturedScalarNote(value, confirmed.Value);
                }
            }
        }

        runspace.NotifyHierarchyFindChanged();

        bool IsCurrent() => !_isDisposing && ReferenceEquals(SelectedRunspace, runspace) &&
            ReferenceEquals(runspace.ResultHistory, history) && !history.IsCancellationRequested;
    }

    private void RefreshResultsAfterCollectionEdit(RunspaceTabViewModel runspace, CancellationTokenSource history,
        IResultHierarchyCollectionEdit edit)
    {
        if (_isDisposing || !ReferenceEquals(runspace.ResultHistory, history) || history.IsCancellationRequested)
        {
            return;
        }

        if (_pendingHierarchyPages.TryGetValue(history, out var pending))
        {
            pending.RecordCollectionEdit(edit);
        }
        if (_publishedHierarchyObjects.TryGetValue(history, out var owners) && owners.TryGetValue(edit.Owner, out var published) &&
            published.Notes.TryGetValue(edit.Member, out var notes))
        {
            foreach (var note in notes)
            {
                edit.Apply(note);
            }
            runspace.NotifyHierarchyFindChanged();
        }
        if (edit is not ResultHierarchyArrayEdit array)
        {
            return; // The grouped cell for a dictionary shows its unchanged CLR type, not its entries.
        }
        if (runspace.TableProjectionRequest is { } request)
        {
            _pendingTableArrayEdits.GetOrCreateValue(request).Add(array);
        }
        if (runspace.CachedResultProjection is { } table)
        {
            var patched = array.ApplyToTable(table);
            if (!ReferenceEquals(patched, table))
            {
                runspace.CachedResultProjection = patched;
                RefreshVisibleResultRows(runspace);
            }
        }
    }

    private void LoadHierarchyBranch(RunspaceTabViewModel runspace, HierarchicalResultNodeViewModel node)
    {
        if (_isDisposing || node.TakeLoader() is not { } readBranch)
        {
            return;
        }

        var history = runspace.ResultHistory;
        var lifetime = history.Token;
        var pending = _pendingHierarchyPages.GetOrCreateValue(history);
        var readStart = pending.BeginRead();
        var valueAtRead = node.RawValue;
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
                    if (!ReferenceEquals(valueAtRead, node.RawValue))
                    {
                        pending.CompleteRead(readStart, null, null);
                        return;
                    }
                    pending.CompleteRead(readStart, node.RawValue, children);
                    TrackHierarchyPage(history, node, children);
                    node.CompleteLoading(children);
                    runspace.NotifyHierarchyFindChanged();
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

        var history = runspace.ResultHistory;
        var lifetime = history.Token;
        var pending = _pendingHierarchyPages.GetOrCreateValue(history);
        var readStart = pending.BeginRead();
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
                pending.CompleteRead(readStart, null, null);
                return;
            }

            var selection = source.RowSelection!;
            var reveal = ReferenceEquals(SelectedRunspace, runspace) && runspace.ShowHierarchicalResults &&
                ReferenceEquals(selection.SelectedItem, continuation);
            pending.CompleteRead(readStart, parent.RawValue, page);
            TrackHierarchyPage(history, parent, page);
            parent.AppendPage(continuation, page);
            runspace.NotifyHierarchyFindChanged();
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
        runspace.GroupedFilter = null;
        runspace.GroupedFilterExpansion = null;
        runspace.LastRichOutputPresentationAt = 0;
        _resultPresentationSync.Add(runspace);
        try
        {
            runspace.RememberGroupedResultColumnWidths();
            // Sort and grouping preferences belong to the runspace; row identities belong to this result history.
            runspace.GroupedResultsTreeSource = null;
            runspace.HierarchicalResultRoots.Clear();
            runspace.NotifyHierarchyFindChanged();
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

    private void RetireResultHistory(RunspaceTabViewModel runspace)
    {
        _publishedHierarchyObjects.Remove(runspace.ResultHistory);
        _pendingHierarchyPages.Remove(runspace.ResultHistory);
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

    internal bool ApplyGroupedResultColumnVisibility(RunspaceTabViewModel runspace, IReadOnlySet<string> shown)
    {
        if (!CanChangeGroupedColumns(runspace) || runspace.IsBusy || !runspace.ApplyGroupedResultColumnVisibility(shown))
        {
            return false;
        }

        RefreshGroupedResultColumns(runspace);
        return true;
    }

    internal bool MoveGroupedResultColumn(RunspaceTabViewModel runspace, string column, string anchor, bool after)
    {
        if (!CanChangeGroupedColumns(runspace) || !runspace.MoveGroupedResultColumn(column, anchor, after))
        {
            return false;
        }
        RefreshGroupedResultColumns(runspace);
        return true;
    }

    internal bool ResetGroupedResultColumnOrder(RunspaceTabViewModel runspace)
    {
        if (!CanChangeGroupedColumns(runspace) || !runspace.ResetGroupedResultColumnOrder())
        {
            return false;
        }
        RefreshGroupedResultColumns(runspace);
        return true;
    }

    private bool CanChangeGroupedColumns(RunspaceTabViewModel runspace) =>
        ReferenceEquals(SelectedRunspace, runspace) && runspace.SelectedWorkspaceTab == RunspaceWorkspaceTab.ResultsExplorer &&
        runspace.ShowGroupedResults && runspace.VisibleResultRows.Count > 0;

    private void RefreshGroupedResultColumns(RunspaceTabViewModel runspace)
    {
        if (runspace.GroupedResultsTreeSource is not { } prior)
        {
            return;
        }

        // The expander must move with the first displayed column. Rebuild column bindings, not the result tree.
        var source = CreateGroupedResultSourceWithLayout(runspace, runspace.GetDisplayedGroupedResultColumns(), prior.Items);
        if (_groupedOutputPaths.TryGetValue(prior, out var paths))
        {
            _groupedOutputPaths.Add(source, paths);
        }
        PublishGroupedResultSource(runspace, source, prior.Items.Any(node => node.IsGroupExpanded),
            prior.RowSelection?.SelectedIndex ?? default);
        // Both sources observe the retained child collections until the retired binding is released.
        prior.Dispose();
        ApplyActiveResultSelection(runspace, inspect: false);
    }

    private void RefreshGroupedResultsTree(RunspaceTabViewModel runspace, IReadOnlyList<ResultTableRow> sortedRows)
    {
        var prior = runspace.GroupedResultsTreeSource;
        var priorSelection = prior?.RowSelection?.SelectedItem;
        var selectedRow = priorSelection?.Row;
        var expandedKeys = runspace.GroupedFilterExpansion ?? [];
        if (prior is not null)
        {
            RememberExpanded(prior.Items);
        }
        var displayed = runspace.GetDisplayedGroupedResultColumns();
        var nodes = BuildResultTreeNodes(runspace, sortedRows, displayed.FirstOrDefault() ?? "Result").ToArray();
        var source = CreateGroupedResultSourceWithLayout(runspace, displayed, nodes);
        runspace.ResultGroups.Clear();
        foreach (var group in nodes.Select(node => node.Group).OfType<ResultGroupViewModel>())
        {
            runspace.ResultGroups.Add(group);
        }

        var selectedPath = default(IndexPath);
        var outputPaths = new Dictionary<int, IndexPath>(sortedRows.Count);
        RestoreBranch(nodes, default);
        _groupedOutputPaths.Add(source, outputPaths);
        PublishGroupedResultSource(runspace, source, expandedKeys.Count > 0, selectedPath);

        void RememberExpanded(IEnumerable<ResultTreeNodeViewModel> branch)
        {
            // Collapsing a parent hides its children, but must not discard their own disclosure state.
            foreach (var node in branch)
            {
                if (node.GroupPath is { } key)
                {
                    if (node.IsGroupExpanded)
                    {
                        expandedKeys.Add(key);
                    }
                    else
                    {
                        expandedKeys.Remove(key);
                    }
                    RememberExpanded(node.Children);
                }
            }
        }

        void RestoreBranch(IReadOnlyList<ResultTreeNodeViewModel> branch, IndexPath parent)
        {
            for (var i = 0; i < branch.Count; i++)
            {
                var node = branch[i];
                var path = parent.Append(i);
                if (node.GroupPath is { } key)
                {
                    node.IsGroupExpanded = expandedKeys.Contains(key);
                    if (key == priorSelection?.GroupPath)
                    {
                        selectedPath = path;
                    }
                    RestoreBranch(node.Children, path);
                }
                else if (node.Row is { } row)
                {
                    outputPaths.Add(row.OutputIndex, path);
                    if (ReferenceEquals(row, selectedRow))
                    {
                        selectedPath = path;
                    }
                }
            }
        }
    }

    internal bool TryGetGroupedOutputPath(HierarchicalTreeDataGridSource<ResultTreeNodeViewModel> source,
        int outputIndex, out IndexPath path)
    {
        path = default;
        return _groupedOutputPaths.TryGetValue(source, out var paths) && paths.TryGetValue(outputIndex, out path);
    }

    private HierarchicalTreeDataGridSource<ResultTreeNodeViewModel> CreateGroupedResultSourceWithLayout(
        RunspaceTabViewModel runspace, string[] displayed, IEnumerable<ResultTreeNodeViewModel> nodes)
    {
        runspace.RememberGroupedResultColumnWidths();
        var source = CreateResultsTreeSource(displayed, nodes);
        var sortByColumn = runspace.ActiveResultSort.ToDictionary(key => key.Column, StringComparer.Ordinal);
        foreach (var column in source.Columns)
        {
            if (column.Tag is string name && sortByColumn.TryGetValue(name, out var key))
            {
                column.SortDirection = key.Descending ? ListSortDirection.Descending : ListSortDirection.Ascending;
            }
        }
        runspace.RestoreGroupedResultColumnWidths(source.Columns);
        return source;
    }

    private void PublishGroupedResultSource(RunspaceTabViewModel runspace, HierarchicalTreeDataGridSource<ResultTreeNodeViewModel> source,
        bool restoreDisclosure, IndexPath selectedPath)
    {
        if (restoreDisclosure)
        {
            source.ExpandCollapseRecursive(node => node.IsGroupExpanded);
        }
        source.RowExpanded += (_, args) =>
        {
            args.Row.Model.IsGroupExpanded = true;
            if (args.Row.Children is { } children)
            {
                foreach (var child in children)
                {
                    if (child.Model.IsGroup)
                    {
                        child.IsExpanded = child.Model.IsGroupExpanded;
                    }
                }
            }
        };
        source.RowCollapsed += (_, args) => args.Row.Model.IsGroupExpanded = false;
        if (selectedPath.Count > 0)
        {
            if (selectedPath.Count > 1)
            {
                source.Expand(selectedPath.Slice(0, selectedPath.Count - 1));
            }
            source.RowSelection!.SelectedIndex = selectedPath;
        }

        TrackResultSelection(runspace, source, ResultExplorerMode.Grouped);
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
            if (group is null && selection?.SelectedIndex is { Count: > 1 } index &&
                source!.TryGetModelAt(index.Slice(0, index.Count - 1), out var parent))
            {
                group = parent;
            }

            runspace.SelectedHierarchicalResultNode = null;
            runspace.SelectedResultGroup = group?.Group;
            runspace.SelectedResultRow = node?.Row;
            if (inspect && !runspace.IsDebuggerStopped && node?.Row?.Source is { } value)
            {
                EnsureInspectorTarget(runspace, value, "Results grid", "Selected result row", select: true);
            }
        }

        UpdateResultPresentationSummary(runspace);
    }
}
