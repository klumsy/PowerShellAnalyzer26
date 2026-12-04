using System.Runtime.CompilerServices;
using Avalonia.Threading;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    private const int InlineGroupedLayoutLimit = 512;
    private readonly ConditionalWeakTable<RunspaceTabViewModel, GroupedLayoutQueue> _groupedLayoutQueues = new();

    private void RefreshVisibleResultRows(RunspaceTabViewModel runspace, bool appended = false)
    {
        if (_isDisposing || runspace.IsRetired || runspace.CachedResultProjection is not { } table) return;
        EnsureResultPresentationOptions(runspace, table);
        var input = CaptureGroupedLayout(runspace, table, runspace.GroupedFilter);
        var queue = _groupedLayoutQueues.GetOrCreateValue(runspace);
        if (queue.Active is null && table.Rows.Count <= InlineGroupedLayoutLimit && input.Filter is not { HasPreparedMatches: false })
        {
            ApplyGroupedLayout(runspace, table, _groupedResultLayout.Build(input, runspace.ResultHistory.Token));
            return;
        }

        // A newer capture can follow a valid prefix. Changing criteria or editing a value invalidates it.
        if (queue.Active is { } active && (!appended || !SameArrangement(active.Input, input))) active.Lifetime.Cancel();
        queue.Next = input;
        StartNextGroupedLayout(runspace, queue);
    }

    private void StartNextGroupedLayout(RunspaceTabViewModel runspace, GroupedLayoutQueue queue)
    {
        if (queue.Active is not null || queue.Next is not { } next || _isDisposing || runspace.IsRetired) return;
        queue.Next = null;
        var history = runspace.ResultHistory;
        var lifetime = CancellationTokenSource.CreateLinkedTokenSource(history.Token);
        var work = queue.Active = new(next, lifetime);
        runspace.IsGroupedResultsUpdating = true;
        _ = BuildAsync();

        async Task BuildAsync()
        {
            GroupedResultLayout? layout = null;
            string? failure = null;
            try
            {
                layout = await Task.Run(() => _groupedResultLayout.Build(next, lifetime.Token), lifetime.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
            catch (Exception error) { failure = error.Message; }

            await _uiDispatcher.InvokeAsync(() =>
            {
                var cancelled = lifetime.IsCancellationRequested;
                lifetime.Dispose();
                if (_isDisposing || runspace.IsRetired || !ReferenceEquals(runspace.ResultHistory, history) ||
                    !ReferenceEquals(queue.Active, work)) return;
                queue.Active = null;
                if (!cancelled && IsCurrentGroupedArrangement(runspace, next))
                {
                    if (layout is not null) ApplyGroupedLayout(runspace, next.Table, layout);
                    else if (failure is not null) runspace.ResultSummaryText = $"Could not arrange captured rows: {failure}";
                }
                if (queue.Next is not null) StartNextGroupedLayout(runspace, queue);
                else runspace.IsGroupedResultsUpdating = false;
            }, DispatcherPriority.Background);
        }
    }

    private static GroupedResultLayoutInput CaptureGroupedLayout(RunspaceTabViewModel runspace, ResultTableProjection table,
        GroupedResultFilter? filter) => new(table, runspace.ActiveResultSort,
            runspace.ActiveResultGroupKeys.Select(RunspaceTabViewModel.ResultGroupColumnKey).ToArray(), filter,
            runspace.GetDisplayedGroupedResultColumns().FirstOrDefault() ?? table.Columns.FirstOrDefault() ?? "Result",
            runspace.EffectiveGroupOrder(table.Columns));

    private static bool SameArrangement(GroupedResultLayoutInput left, GroupedResultLayoutInput right) =>
        ReferenceEquals(left.Filter, right.Filter) && left.GroupOrder == right.GroupOrder &&
        left.Sort.SequenceEqual(right.Sort) && left.GroupColumns.SequenceEqual(right.GroupColumns);

    private static bool IsCurrentGroupedArrangement(RunspaceTabViewModel runspace, GroupedResultLayoutInput input) =>
        ReferenceEquals(runspace.GroupedFilter, input.Filter) && runspace.EffectiveGroupOrder(input.Table.Columns) == input.GroupOrder &&
        runspace.ActiveResultSort.SequenceEqual(input.Sort) &&
        runspace.ActiveResultGroupKeys.Select(RunspaceTabViewModel.ResultGroupColumnKey).SequenceEqual(input.GroupColumns);

    private void ApplyGroupedLayout(RunspaceTabViewModel runspace, ResultTableProjection table, GroupedResultLayout layout)
    {
        ReplaceCollection(runspace.VisibleResultColumns, table.Columns);
        runspace.VisibleResultRows = layout.Rows;
        runspace.ResultGroups = layout.Groups;
        PublishGroupedLayout(runspace, layout);
        ApplyActiveResultSelection(runspace, inspect: false);
    }

    private sealed class GroupedLayoutQueue
    {
        public GroupedLayoutWork? Active { get; set; }
        public GroupedResultLayoutInput? Next { get; set; }
    }

    private sealed record GroupedLayoutWork(GroupedResultLayoutInput Input, CancellationTokenSource Lifetime);
}
