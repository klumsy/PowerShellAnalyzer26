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
    private readonly ConditionalWeakTable<object, List<Func<ResultTableProjection, ResultTableProjection>>> _pendingTableEdits = new();
    private readonly ConditionalWeakTable<HierarchicalTreeDataGridSource<ResultTreeNodeViewModel>,
        PublishedGroupedLayout> _publishedGroupedLayouts = new();
    private readonly HashSet<RunspaceTabViewModel> _inspectorSourceNavigation = [];

    internal void NavigateToInspectorSource(RunspaceTabViewModel runspace, Action navigate)
    {
        if (!_inspectorSourceNavigation.Add(runspace)) return;
        try { navigate(); }
        finally { _inspectorSourceNavigation.Remove(runspace); }
    }

    private sealed class PublishedGroupedLayout(GroupedResultLayout layout)
    {
        public GroupedResultLayout Layout { get; } = layout;
        public HashSet<ResultGroupPath> DisclosedPaths { get; } = [];
    }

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
                    if (_pendingTableEdits.TryGetValue(request, out var edits))
                    {
                        foreach (var edit in edits)
                        {
                            table = edit(table);
                        }
                        _pendingTableEdits.Remove(request);
                    }
                    runspace.CachedResultProjection = table;
                    TrackHierarchyCaptions(history, roots);
                    runspace.HierarchicalResultRoots.AddRange(roots);
                    runspace.NotifyHierarchyFindChanged();
                    RefreshVisibleResultRows(runspace, appended: true);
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
            if (child.CapturedScalarNoteType is null && !child.IsCapturedSequenceNote && !child.IsCapturedDictionaryNote)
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
        object owner, ObjectInspectionSnapshot? before, ObjectInspectionEntry confirmed, string? caption,
        InspectorTargetViewModel? target = null)
    {
        if (!IsCurrent() || confirmed is not { RawValue: { } value, ValueType: { } type } ||
            ResultHierarchyProjection.GetScalarType(value) != type)
        {
            return;
        }

        if (_pendingHierarchyPages.TryGetValue(history, out var pending))
        {
            pending.RecordEdit(owner, before, confirmed, caption);
        }

        if (caption is not null && target is not null)
        {
            target.RefreshPassiveIdentity(caption);
            if (IsCurrent() && ReferenceEquals(runspace.SelectedInspectorTarget, target))
            {
                runspace.InspectorSourceDetailText = target.DetailText;
            }
        }

        if (!_publishedHierarchyObjects.TryGetValue(history, out var owners) || !owners.TryGetValue(owner, out var published))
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
        if (edit is not ResultHierarchySequenceEdit sequence)
        {
            return; // The grouped cell for a dictionary shows its unchanged CLR type, not its entries.
        }
        RefreshCapturedResultTable(runspace, sequence.ApplyToTable);
    }

    private void RefreshCapturedResultTable(RunspaceTabViewModel runspace, Func<ResultTableProjection, ResultTableProjection> patch)
    {
        if (runspace.TableProjectionRequest is { } request)
        {
            _pendingTableEdits.GetOrCreateValue(request).Add(patch);
        }
        if (runspace.CachedResultProjection is { } table)
        {
            var patched = patch(table);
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
        runspace.InspectorStoredUndo = null;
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
        runspace.GroupedFilter = runspace.KeepGroupedResultFilter ? runspace.GroupedFilter?.ForNextCapture() : null;
        runspace.GroupedFilterExpansion = null;
        runspace.LastRichOutputPresentationAt = 0;
        _resultPresentationSync.Add(runspace);
        try
        {
            runspace.RememberGroupedResultColumnWidths();
            // Sort and grouping preferences belong to the runspace; row identities belong to this result history.
            var prior = runspace.GroupedResultsTreeSource;
            runspace.GroupedResultsTreeSource = null;
            prior?.Dispose();
            runspace.HierarchicalResultRoots.Clear();
            runspace.NotifyHierarchyFindChanged();
            runspace.ResultRows.Clear();
            runspace.VisibleResultRows = [];
            runspace.VisibleResultColumns.Clear();
            runspace.ResultGroups = [];
            runspace.IsGroupedResultsUpdating = false;
        }
        finally
        {
            _resultPresentationSync.Remove(runspace);
        }

        ApplyActiveResultSelection(runspace, inspect: false);
    }

    private void RetireResultHistory(RunspaceTabViewModel runspace)
    {
        runspace.ClearInspectorDrill();
        runspace.ClearResultMarks();
        _groupedLayoutQueues.Remove(runspace);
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
        _publishedGroupedLayouts.TryGetValue(prior, out var published);
        if (published is not null)
        {
            _publishedGroupedLayouts.Add(source, published);
        }
        PublishGroupedResultSource(runspace, source, published, prior.Items.Any(node => node.IsGroup && node.IsGroupExpanded),
            prior.RowSelection?.SelectedIndex ?? default, prior.RowSelection?.SelectedIndexes.ToArray());
        // Both sources observe the retained child collections until the retired binding is released.
        prior.Dispose();
        ApplyActiveResultSelection(runspace, inspect: false);
    }

    private void PublishGroupedLayout(RunspaceTabViewModel runspace, GroupedResultLayout layout)
    {
        var prior = runspace.GroupedResultsTreeSource;
        var priorSelection = prior?.RowSelection?.SelectedItem;
        var expandedKeys = runspace.GroupedFilterExpansion ?? [];
        if (prior is not null && _publishedGroupedLayouts.TryGetValue(prior, out var previous))
        {
            // Only paths ever opened can change a remembered disclosure. Do not scan captured leaves.
            foreach (var key in previous.DisclosedPaths)
            {
                if (previous.Layout.GroupPaths[key].Node.IsGroupExpanded) expandedKeys.Add(key);
                else expandedKeys.Remove(key);
            }
        }
        var published = new PublishedGroupedLayout(layout);
        foreach (var key in expandedKeys)
        {
            if (!layout.GroupPaths.TryGetValue(key, out var location)) continue;
            location.Node.IsGroupExpanded = true;
            published.DisclosedPaths.Add(key);
        }

        var selectedPath = default(IndexPath);
        if (priorSelection?.GroupPath is { } groupKey && layout.GroupPaths.TryGetValue(groupKey, out var selectedGroup))
        {
            selectedPath = selectedGroup.Index;
        }
        else if (priorSelection?.Row is { } selectedRow)
        {
            layout.OutputPaths.TryGetValue(selectedRow.OutputIndex, out selectedPath);
        }

        var source = CreateGroupedResultSourceWithLayout(runspace, runspace.GetDisplayedGroupedResultColumns(), layout.Nodes);
        _publishedGroupedLayouts.Add(source, published);
        var retained = prior?.RowSelection is { Count: > 1 } selection
            ? selection.SelectedItems.OfType<ResultTreeNodeViewModel>().Select(FindNewPath).Where(path => path.Count > 0).ToArray() : null;
        PublishGroupedResultSource(runspace, source, published, published.DisclosedPaths.Count > 0, selectedPath, retained);
        prior?.Dispose();

        IndexPath FindNewPath(ResultTreeNodeViewModel previous)
        {
            if (previous.Row is { } row && layout.OutputPaths.TryGetValue(row.OutputIndex, out var output)) return output;
            return previous.GroupPath is { } key && layout.GroupPaths.TryGetValue(key, out var group) ? group.Index : default;
        }
    }

    internal bool TryGetGroupedOutputPath(HierarchicalTreeDataGridSource<ResultTreeNodeViewModel> source,
        int outputIndex, out IndexPath path)
    {
        path = default;
        return _publishedGroupedLayouts.TryGetValue(source, out var published) && published.Layout.OutputPaths.TryGetValue(outputIndex, out path);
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
        PublishedGroupedLayout? published, bool restoreDisclosure, IndexPath selectedPath, IReadOnlyList<IndexPath>? selectedPaths = null)
    {
        if (published is not null)
        {
            foreach (var index in runspace.MarkedResultIndexes)
                if (published.Layout.OutputPaths.TryGetValue(index, out var path) &&
                    source.TryGetModelAt(path, out var node) && node?.Row?.OutputIndex == index)
                    node.IsMarked = true;
        }
        if (restoreDisclosure)
        {
            source.ExpandCollapseRecursive(node => node.IsGroupExpanded);
        }
        source.RowExpanded += (_, args) =>
        {
            args.Row.Model.IsGroupExpanded = true;
            if (args.Row.Model.GroupPath is { } key) published?.DisclosedPaths.Add(key);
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
        var selection = source.RowSelection!;
        selection.SingleSelect = false;
        if (selectedPath.Count > 0)
        {
            if (selectedPath.Count > 1)
            {
                source.Expand(selectedPath.Slice(0, selectedPath.Count - 1));
            }
            selection.SelectedIndex = selectedPath;
        }
        if (selectedPaths is { Count: > 0 })
        {
            // Restore by model identity, but never open extra groups just to restore a range.
            selection.BeginBatchUpdate();
            try
            {
                foreach (var path in selectedPaths.Order())
                    if (path != selectedPath && GroupedResultSelection.IsVisible(source, path)) selection.Select(path);
            }
            finally
            {
                selection.EndBatchUpdate();
            }
            if (selection.Count > 0)
            {
                selection.AnchorIndex = selection.SelectedIndex;
                selection.RangeAnchorIndex = selection.SelectedIndex;
            }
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
            if (!IsCurrent()) return;
            if (mode == ResultExplorerMode.Grouped)
                GroupedResultSelection.RemoveHidden(selection, selected => path.IsAncestorOf(selected), path);
            else if (path.IsAncestorOf(selection.SelectedIndex))
            {
                selection.SelectedIndex = path;
            }
        };
    }

    private void ApplyActiveResultSelection(RunspaceTabViewModel runspace, bool inspect)
    {
        inspect &= !_inspectorSourceNavigation.Contains(runspace);
        if (runspace.IsHierarchicalResultsMode)
        {
            var selection = runspace.HierarchicalResultsTreeSource?.RowSelection;
            var node = selection?.SelectedItem;
            runspace.SelectedResultGroup = null;
            runspace.SelectedResultRow = null;
            runspace.SelectedHierarchicalResultNode = node;
            if (inspect && !runspace.IsDebuggerStopped && node?.RawValue is { } value)
            {
                var origin = selection!.SelectedIndex is { Count: > 0 } path ? runspace.CaptureInspectorResultSource(path[0]) : null;
                EnsureInspectorTarget(runspace, value, "Results hierarchy", node.Name, select: true, resultSource: origin);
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
            if (inspect && !runspace.IsDebuggerStopped && node?.Row is { Source: { } value, OutputIndex: var outputIndex })
            {
                EnsureInspectorTarget(runspace, value, "Results grid", "Selected result row", select: true,
                    resultSource: runspace.CaptureInspectorResultSource(outputIndex));
            }
        }

        UpdateResultPresentationSummary(runspace);
    }
}
