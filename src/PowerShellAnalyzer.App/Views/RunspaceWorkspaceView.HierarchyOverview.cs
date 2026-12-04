using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Models.TreeDataGrid;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Threading;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class RunspaceWorkspaceView
{
    private readonly ConditionalWeakTable<CancellationTokenSource, HierarchyOverview> _hierarchyOverviews = new();
    private long _hierarchyOverviewReveal;

    private MenuItem HierarchyOverviewAction(RunspaceTabViewModel runspace,
        HierarchicalTreeDataGridSource<HierarchicalResultNodeViewModel> source, Func<bool> closeCurrentMenu)
    {
        var history = runspace.ResultHistory;
        _hierarchyOverviews.TryGetValue(history, out var saved);
        var item = new MenuItem
        {
            Header = saved is null ? "Show Only Output Rows" : "Restore Open Branches",
            IsEnabled = saved is not null || source.Rows.Count > runspace.HierarchicalResultRoots.Count,
            InputGesture = new KeyGesture(Key.G, (OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control) | KeyModifiers.Shift),
            StaysOpenOnClick = true,
        };
        item.Click += (_, _) =>
        {
            if (closeCurrentMenu()) TryToggleHierarchyOverview(runspace, source, history, saved);
        };
        return item;
    }

    private bool TryToggleHierarchyOverview()
    {
        if (_trackedRunspace is not { HierarchicalResultsTreeSource: { } source } runspace ||
            !IsCurrentResultActionGrid(HierarchicalResultsTreeGrid, runspace)) return false;

        var history = runspace.ResultHistory;
        _hierarchyOverviews.TryGetValue(history, out var saved);
        TryToggleHierarchyOverview(runspace, source, history, saved);
        return true;
    }

    private void TryToggleHierarchyOverview(RunspaceTabViewModel runspace,
        HierarchicalTreeDataGridSource<HierarchicalResultNodeViewModel> source, CancellationTokenSource history,
        HierarchyOverview? saved)
    {
        var grid = HierarchicalResultsTreeGrid;
        if (!OwnsCapture() || source.RowSelection is not { } selection) return;

        var priorPath = selection.SelectedIndex;
        var priorNode = selection.SelectedItem;
        var focus = TopLevel.GetTopLevel(grid)?.FocusManager;
        var focusOrigin = focus?.GetFocusedElement();
        if (grid.QueryCancelSelection() || !OwnsCapture() || priorPath != selection.SelectedIndex ||
            !ReferenceEquals(priorNode, selection.SelectedItem) || !ReferenceEquals(focusOrigin, focus?.GetFocusedElement())) return;

        if (saved is null)
        {
            if (source.Rows.Count == runspace.HierarchicalResultRoots.Count) return;
            var open = source.Rows.OfType<HierarchicalRow<HierarchicalResultNodeViewModel>>()
                .Where(row => row.Indent == 0 && row.IsExpanded).Select(row => row.Model).ToHashSet();
            if (open.Count == 0) return;

            var landing = priorPath.Count > 1 ? priorPath.Slice(0, 1) : priorPath;
            if (landing != priorPath) selection.SelectedIndex = landing;
            _hierarchyOverviews.Add(history, new(open, priorPath, priorNode, landing, selection.SelectedItem));
            source.SetRootExpansion(node => open.Contains(node) ? false : null);
        }
        else
        {
            // Don't steal a selection made while browsing the output rows.
            var restoreSelection = priorPath == saved.LandingPath && ReferenceEquals(priorNode, saved.LandingNode);
            _hierarchyOverviews.Remove(history);
            source.SetRootExpansion(node => saved.OpenRoots.Contains(node) ? true : null);
            if (!OwnsSource()) return;
            if (restoreSelection && saved.SelectedNode is not null && selection.SelectedIndex == priorPath &&
                ReferenceEquals(selection.SelectedItem, priorNode) &&
                source.TryGetModelAt(saved.SelectedPath, out var current) && ReferenceEquals(current, saved.SelectedNode) &&
                source.Rows.ModelIndexToRowIndex(saved.SelectedPath) >= 0)
                selection.SelectedIndex = saved.SelectedPath;
        }

        var path = selection.SelectedIndex;
        var node = selection.SelectedItem;
        var request = ++_hierarchyOverviewReveal;
        Dispatcher.UIThread.Post(() =>
        {
            if (path.Count == 0 || !CanFocus() || source.Rows.ModelIndexToRowIndex(path) is not (>= 0 and var index)) return;
            if (grid.RowsPresenter?.BringIntoView(index) is TreeDataGridRow row && CanFocus() && ReferenceEquals(row.Model, node))
                row.TryGetCell(0)?.Focus(NavigationMethod.Tab);
        }, DispatcherPriority.Loaded);

        bool OwnsSource() => IsCurrentResultActionGrid(grid, runspace) && ReferenceEquals(runspace.ResultHistory, history) &&
            !history.IsCancellationRequested && ReferenceEquals(grid.Source, source);

        bool OwnsCapture() => OwnsSource() && (_hierarchyOverviews.TryGetValue(history, out var active)
            ? ReferenceEquals(active, saved) : saved is null);

        bool CanFocus() => request == _hierarchyOverviewReveal && OwnsSource() && selection.SelectedIndex == path &&
            ReferenceEquals(selection.SelectedItem, node) &&
            (ReferenceEquals(focus?.GetFocusedElement(), focusOrigin) || focus?.GetFocusedElement() is null or TopLevel || grid.IsFocused);
    }

    private sealed record HierarchyOverview(HashSet<HierarchicalResultNodeViewModel> OpenRoots,
        IndexPath SelectedPath, HierarchicalResultNodeViewModel? SelectedNode,
        IndexPath LandingPath, HierarchicalResultNodeViewModel? LandingNode);
}
