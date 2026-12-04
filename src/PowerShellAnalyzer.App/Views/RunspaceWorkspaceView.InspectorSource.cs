using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Threading;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class RunspaceWorkspaceView
{
    internal void RevealInspectorResultSource(RunspaceTabViewModel runspace, InspectorResultSource origin)
    {
        if (_viewModel is not { } owner || !IsOriginCurrent()) return;

        var index = origin.OutputIndex;
        if (!runspace.IsHierarchicalResultsMode && !runspace.IsGroupedResultsUpdating &&
            TryGetGroupedResultDestination(runspace, index, out var grouped) && ReferenceEquals(grouped.Node.Row?.Source, origin.Value))
        {
            Reveal(ResultsTreeGrid, grouped.Source, grouped.Path, grouped.Node, hierarchical: false);
        }
        else if (runspace.HierarchicalResultsTreeSource is { } hierarchy &&
                 hierarchy.TryGetModelAt(new IndexPath(index), out var root) && ReferenceEquals(root.RawValue, origin.Value))
        {
            Reveal(HierarchicalResultsTreeGrid, hierarchy, new IndexPath(index), root, hierarchical: true);
        }
        else
        {
            owner.StatusText = $"Output {index + 1} is not ready in Results Explorer.";
        }

        bool IsOriginCurrent() => ReferenceEquals(_trackedRunspace, runspace) &&
            ReferenceEquals(_viewModel?.SelectedRunspace, runspace) && ReferenceEquals(runspace.GetInspectedResultSource(), origin);

        void Reveal<T>(TreeDataGrid grid, HierarchicalTreeDataGridSource<T> source, IndexPath path, T expected, bool hierarchical) where T : class
        {
            if (source.RowSelection is not { } selection) return;
            var startingTab = runspace.SelectedWorkspaceTab;
            var startingMode = runspace.SelectedResultExplorerMode;
            var priorSelection = selection.SelectedIndex;
            var focus = TopLevel.GetTopLevel(this)?.FocusManager;
            var originFocus = focus?.GetFocusedElement();
            if (grid.QueryCancelSelection() || !OwnsOriginalSelection()) return;

            for (var depth = 1; depth < path.Count; depth++)
            {
                source.Expand(path.Slice(0, depth));
                if (!OwnsOriginalSelection()) return;
            }

            var applied = false;
            owner.NavigateToInspectorSource(runspace, () =>
            {
                selection.SelectedIndex = path;
                if (!CanReveal() || !ReferenceEquals(selection.SelectedItem, expected)) return;
                runspace.IsHierarchicalResultsMode = hierarchical;
                if (!IsOriginCurrent() || !DestinationStillMatches() || !ReferenceEquals(selection.SelectedItem, expected)) return;
                runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.ResultsExplorer;
                applied = IsOriginCurrent() && runspace.SelectedWorkspaceTab == RunspaceWorkspaceTab.ResultsExplorer &&
                    runspace.IsHierarchicalResultsMode == hierarchical && ReferenceEquals(selection.SelectedItem, expected);
            });
            if (!applied) return;

            var request = ++_groupChildRevealRequest;
            owner.StatusText = $"Showing source output {index + 1} in {(hierarchical ? "Hierarchy" : "Grouped Results")}.";
            Dispatcher.UIThread.Post(() =>
            {
                if (CanFocusDestination() && source.Rows.ModelIndexToRowIndex(path) is >= 0 and var rowIndex &&
                    grid.RowsPresenter?.BringIntoView(rowIndex) is TreeDataGridRow row && CanFocusDestination() &&
                    ReferenceEquals(row.Model, expected))
                    row.TryGetCell(0)?.Focus(NavigationMethod.Tab);
            }, DispatcherPriority.Loaded);

            bool DestinationStillMatches() => (hierarchical || !runspace.IsGroupedResultsUpdating) && ReferenceEquals(source, hierarchical
                    ? runspace.HierarchicalResultsTreeSource : (object?)runspace.GroupedResultsTreeSource) &&
                source.TryGetModelAt(path, out var node) && ReferenceEquals(node, expected);

            bool CanReveal() => IsOriginCurrent() && DestinationStillMatches() && runspace.SelectedWorkspaceTab == startingTab &&
                runspace.SelectedResultExplorerMode == startingMode && ReferenceEquals(focus?.GetFocusedElement(), originFocus);

            bool OwnsOriginalSelection() => CanReveal() && selection.SelectedIndex == priorSelection;

            bool CanFocusDestination() => request == _groupChildRevealRequest && IsOriginCurrent() &&
                IsCurrentResultActionGrid(grid, runspace) && ReferenceEquals(grid.Source, source) && DestinationStillMatches() &&
                ReferenceEquals(selection.SelectedItem, expected) &&
                (focus?.GetFocusedElement() is null or TopLevel || ReferenceEquals(focus.GetFocusedElement(), originFocus));
        }
    }
}
