using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class RunspaceWorkspaceView
{
    private void OnResultColumnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers != KeyModifiers.Alt || e.Key is not (Key.Left or Key.Right or Key.Home) ||
            sender is not TreeDataGrid { Source.Columns: { } columns } grid || e.Source is not Control origin ||
            !ReferenceEquals(origin.FindAncestorOfType<TreeDataGrid>(), grid))
        {
            return;
        }

        var header = origin as TreeDataGridColumnHeader ?? origin.FindAncestorOfType<TreeDataGridColumnHeader>();
        var cell = origin as TreeDataGridCell ?? origin.FindAncestorOfType<TreeDataGridCell>();
        var index = header?.ColumnIndex ?? (cell is { IsEditing: false } ? cell.ColumnIndex : -1);
        if (index < 0 || index >= columns.Count || !(columns[index].CanUserResize ?? grid.CanUserResizeColumns))
        {
            return;
        }

        var hierarchical = ReferenceEquals(grid, HierarchicalResultsTreeGrid);
        if (e.Key == Key.Home)
        {
            columns.SetColumnWidth(index, RunspaceTabViewModel.DefaultResultColumnWidth(hierarchical, index));
        }
        else if (columns[index].ActualWidth is var actual && double.IsFinite(actual))
        {
            const double step = 16;
            var minimum = RunspaceTabViewModel.MinimumResultColumnWidth(hierarchical, index);
            var width = Math.Max(minimum, actual + (e.Key == Key.Left ? -step : step));
            columns.SetColumnWidth(index, new GridLength(width));
        }
        e.Handled = true;
    }
}
