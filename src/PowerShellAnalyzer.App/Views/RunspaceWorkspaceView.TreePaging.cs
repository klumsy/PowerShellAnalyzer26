using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Models.TreeDataGrid;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class RunspaceWorkspaceView
{
    private int _treePagingRevealRevision;

    private void OnTreePagingKeyDown(object? sender, KeyEventArgs e)
    {
        var page = e is { KeyModifiers: KeyModifiers.None, Key: Key.PageUp or Key.PageDown };
        var endpoint = e.KeyModifiers is KeyModifiers.Control or KeyModifiers.Meta && e.Key is Key.Home or Key.End;
        if ((!page && !endpoint) || e.Source is not Control origin ||
            _trackedRunspace is not { } runspace || TopLevel.GetTopLevel(this)?.FocusManager is not { } focus ||
            !ReferenceEquals(focus.GetFocusedElement(), origin)) return;

        var provider = runspace.SelectedWorkspaceTab == RunspaceWorkspaceTab.ProviderExplorer;
        var grid = provider ? ProviderTreeGrid : runspace.ShowGroupedResults ? ResultsTreeGrid : HierarchicalResultsTreeGrid;
        var history = provider ? null : runspace.ResultHistory;
        if (!OwnsGrid() || grid.Source is not { } source ||
            grid.Rows is not { Count: > 0 } rows || grid.RowsPresenter is not { } presenter ||
            grid.RowSelection is not { } selection) return;

        var previous = selection.SelectedIndex;
        var previousModel = selection.SelectedItem;
        var start = rows.ModelIndexToRowIndex(previous);
        var column = 0;
        TreeDataGridRow? originRow = null;
        if (!ReferenceEquals(origin, grid))
        {
            if (origin is not (TreeDataGridCell { IsEditing: false } or TreeDataGridRow)) return;
            originRow = provider ? FindProviderRowTarget(grid, origin, fromKeyboard: true)?.Anchor as TreeDataGridRow :
                FindResultActionRow(grid, origin, allowGridSelection: false)?.Control;
            if (originRow is null) return;
            start = originRow.RowIndex;
            if (origin is TreeDataGridCell cell) column = cell.ColumnIndex;
        }

        var down = e.Key is Key.End or Key.PageDown;
        var step = down ? 1 : -1;
        int destination;
        if (endpoint)
        {
            destination = down ? rows.Count - 1 : 0;
            step = -step;
        }
        else
        {
            if (presenter.FindAncestorOfType<ScrollContentPresenter>() is not { Bounds.Height: > 0 } viewport) return;
            var sample = originRow ?? grid.TryGetRow(start) ?? presenter.GetRealizedElements().OfType<TreeDataGridRow>()
                .FirstOrDefault(row => row.RowIndex >= 0 && row.Bounds.Height > 0);
            if (sample is not { Bounds.Height: > 0 }) return;
            // Use the measured viewport, not the number of realized or overscanned controls.
            var stride = Math.Max(1, (int)(viewport.Bounds.Height / sample.Bounds.Height) - 1);
            destination = start < 0 ? sample.RowIndex : Math.Clamp(start + step * stride, 0, rows.Count - 1);
        }

        e.Handled = true;
        var reveal = ++_treePagingRevealRevision;
        while ((uint)destination < (uint)rows.Count && !IsSelectable(rows[destination])) destination += step;
        if ((uint)destination >= (uint)rows.Count || destination == start ||
            rows[destination] is not IModelIndexableRow { Model: { } model, ModelIndexPath: var path } target) return;

        var selectionChanged = false;
        void ObserveSelection(object? _, EventArgs __) => selectionChanged = true;
        selection.SelectionChanged += ObserveSelection;
        try
        {
            if (grid.QueryCancelSelection() || !IsCurrent() || !origin.IsFocused ||
                presenter.BringIntoView(destination) is not TreeDataGridRow row || !IsCurrent() || !IsLanding(row) ||
                focus.GetFocusedElement() is { } current && !ReferenceEquals(current, origin) &&
                !ReferenceEquals(current, grid) && current is not TopLevel) return;

            var sameColumn = row.TryGetCell(column);
            var landing = CanFocus(sameColumn) ? sameColumn : row.CellsPresenter?.GetRealizedElements().FirstOrDefault(CanFocus);
            if (landing is not null && landing.Focus(NavigationMethod.Directional) && IsCurrent() && IsLanding(row) &&
                ReferenceEquals(focus.GetFocusedElement(), landing))
            {
                selection.SelectedIndex = path;
                if (grid.Scroll is { } scroll)
                {
                    var offset = scroll.Offset;
                    // Virtualized rows can settle at a different height after BringIntoView measures them.
                    // Correct only the vertical reveal, and only while the landing still owns focus and scroll.
                    Dispatcher.UIThread.Post(() =>
                    {
                        if (reveal != _treePagingRevealRevision || scroll.Offset != offset ||
                            !ReferenceEquals(focus.GetFocusedElement(), landing) || !OwnsGrid() ||
                            !ReferenceEquals(grid.Scroll, scroll) || !ReferenceEquals(grid.Source, source) ||
                            !ReferenceEquals(grid.Rows, rows) || !ReferenceEquals(grid.RowSelection, selection) ||
                            selection.SelectedIndex != path || !ReferenceEquals(selection.SelectedItem, model) ||
                            !IsLanding(row) || presenter.FindAncestorOfType<ScrollContentPresenter>() is not { Bounds.Height: > 0 } viewport ||
                            row.TranslatePoint(default, viewport) is not { Y: var top }) return;
                        var delta = top < 0 ? top : top + row.Bounds.Height - viewport.Bounds.Height;
                        if (top < -0.5 || delta > 0.5)
                            scroll.Offset = offset.WithY(offset.Y + delta);
                    }, DispatcherPriority.Loaded);
                }
            }
        }
        finally { selection.SelectionChanged -= ObserveSelection; }

        bool OwnsGrid() => provider
            ? ReferenceEquals(_trackedRunspace, runspace) && ReferenceEquals(_viewModel?.SelectedRunspace, runspace) &&
                runspace.SelectedWorkspaceTab == RunspaceWorkspaceTab.ProviderExplorer && grid.IsEffectivelyVisible &&
                _trackedProviderSource is { } providerSource && ReferenceEquals(runspace.ProviderTreeSource, providerSource) &&
                ReferenceEquals(grid.Source, providerSource)
            : ReferenceEquals(runspace.ResultHistory, history) && history is { IsCancellationRequested: false } &&
                IsCurrentResultActionGrid(grid, runspace);

        bool IsCurrent() => !selectionChanged && OwnsGrid() && ReferenceEquals(grid.Source, source) && ReferenceEquals(grid.Rows, rows) &&
            ReferenceEquals(grid.RowsPresenter, presenter) && ReferenceEquals(grid.RowSelection, selection) &&
            selection.SelectedIndex == previous && ReferenceEquals(selection.SelectedItem, previousModel) &&
            destination < rows.Count && ReferenceEquals(rows[destination], target);

        bool IsLanding(TreeDataGridRow row) => row.IsEffectivelyVisible && row.RowIndex == destination &&
            ReferenceEquals(row.Rows, rows) && ReferenceEquals(row.Model, model);

        static bool IsSelectable(IRow row) => row.Model is not (null or HierarchicalResultNodeViewModel { IsPlaceholder: true }
            or ProviderItemViewModel { IsPlaceholder: true });
        static bool CanFocus(Control? control) => control is { Focusable: true, IsEffectivelyEnabled: true, IsEffectivelyVisible: true };
    }
}
