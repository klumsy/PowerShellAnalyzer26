using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.Views;

public partial class RunspaceWorkspaceView
{
    private void OnResultColumnKeyDown(object? sender, KeyEventArgs e)
    {
        if (ReferenceEquals(sender, ResultsTreeGrid) && IsGroupedColumnHeader(e.Source) &&
            ((e.Key == Key.F10 && e.KeyModifiers == KeyModifiers.Shift) ||
            (e.Key == Key.Apps && e.KeyModifiers == KeyModifiers.None)))
        {
            e.Handled = OpenGroupedResultColumnMenu(fromPointer: false);
            return;
        }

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

    private void OnResultColumnContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        if (IsGroupedColumnHeader(e.Source))
        {
            e.Handled = OpenGroupedResultColumnMenu(e.TryGetPosition(ResultsTreeGrid, out _));
        }
    }

    private bool IsGroupedColumnHeader(object? origin) => origin is Control control &&
        (control as TreeDataGridColumnHeader ?? control.FindAncestorOfType<TreeDataGridColumnHeader>()) is { } header &&
        ReferenceEquals(header.FindAncestorOfType<TreeDataGrid>(), ResultsTreeGrid);

    private bool OpenGroupedResultColumnMenu(bool fromPointer)
    {
        var grid = ResultsTreeGrid;
        if (DataContext is not MainWindowViewModel viewModel || _trackedRunspace is not { } runspace ||
            !IsActiveResultGrid(grid, runspace) || runspace.VisibleResultColumns.Count == 0)
        {
            return false;
        }
        if (grid.ContextMenu?.IsOpen == true)
        {
            return true;
        }

        var names = runspace.VisibleResultColumns.ToArray();
        var history = runspace.ResultHistory;
        var menu = new ContextMenu
        {
            Placement = fromPointer ? PlacementMode.Pointer : PlacementMode.TopEdgeAlignedLeft,
            MaxHeight = 360,
        };
        var choices = new List<(string Name, MenuItem Item)>();
        foreach (var name in names)
        {
            var label = ResultTableColumn.Label(name);
            var item = new MenuItem
            {
                Header = new TextBlock { Text = label, MaxWidth = 240, MaxLines = 1, TextTrimming = TextTrimming.CharacterEllipsis },
                ToggleType = MenuItemToggleType.CheckBox,
                StaysOpenOnClick = true,
            };
            AutomationProperties.SetName(item, label);
            ToolTip.SetTip(item, label);
            item.Click += (_, _) =>
            {
                if (IsCurrent())
                {
                    viewModel.SetGroupedResultColumnVisible(runspace, name, item.IsChecked);
                    UpdateChecks();
                }
                else
                {
                    menu.Close();
                }
            };
            choices.Add((name, item));
            menu.Items.Add(item);
        }
        menu.Items.Add(new Separator());
        var restore = new MenuItem { Header = "Show All Columns" };
        restore.Click += (_, _) =>
        {
            if (IsCurrent())
            {
                viewModel.ShowAllGroupedResultColumns(runspace);
            }
        };
        menu.Items.Add(restore);
        UpdateChecks();
        menu.Closed += (_, _) =>
        {
            if (ReferenceEquals(grid.ContextMenu, menu))
            {
                grid.ClearValue(ContextMenuProperty);
            }
        };
        // Anchor on the grid rather than a recycled header; keep the picker open through column changes.
        grid.ContextMenu = menu;
        menu.Open(grid);
        return true;

        void UpdateChecks()
        {
            var displayed = runspace.GetDisplayedGroupedResultColumns();
            foreach (var (name, item) in choices)
            {
                item.IsChecked = displayed.Contains(name, StringComparer.Ordinal);
                item.IsEnabled = displayed.Length > 1 || !item.IsChecked;
            }
        }

        bool IsCurrent() => ReferenceEquals(DataContext, viewModel) && IsActiveResultGrid(grid, runspace) &&
            ReferenceEquals(runspace.ResultHistory, history) && runspace.VisibleResultColumns.SequenceEqual(names);
    }
}
