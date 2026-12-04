using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Models.TreeDataGrid;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.Views;

public partial class RunspaceWorkspaceView
{
    private Action? CaptureResultColumnKeyboardMenu(Control origin)
    {
        if (ResultsTreeGrid.ContextMenu?.IsOpen == true || _trackedRunspace is not { } runspace ||
            !IsCurrentResultActionGrid(ResultsTreeGrid, runspace) || ResultsTreeGrid.Source is not { } source ||
            GetGroupedHeader(origin) is not { ColumnIndex: >= 0 and var index } header || index >= source.Columns.Count)
            return null;
        var column = source.Columns[index];
        var history = runspace.ResultHistory;
        return () =>
        {
            if (IsCurrentResultActionGrid(ResultsTreeGrid, runspace) && ReferenceEquals(ResultsTreeGrid.Source, source) &&
                ReferenceEquals(runspace.ResultHistory, history) && ReferenceEquals(GetGroupedHeader(origin), header) &&
                header.ColumnIndex == index && index < source.Columns.Count && ReferenceEquals(source.Columns[index], column))
                OpenGroupedResultColumnMenu(origin, fromPointer: false);
        };
    }

    private void OnResultColumnKeyDown(object? sender, KeyEventArgs e)
    {
        if (ReferenceEquals(sender, ResultsTreeGrid) && e.KeyModifiers == (KeyModifiers.Alt | KeyModifiers.Shift) &&
            e.Key is Key.Left or Key.Right && _trackedRunspace is { } owner && _viewModel is { } vm &&
            GetGroupedColumnKey(e.Source) is { } column && IsActiveResultGrid(ResultsTreeGrid, owner))
        {
            var right = e.Key == Key.Right;
            if (GetAdjacentGroupedColumn(owner, column, right) is { } anchor)
            {
                ChangeGroupedColumnAndFollow(owner, column, () => vm.MoveGroupedResultColumn(owner, column, anchor, after: right));
            }
            e.Handled = true;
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
        if (IsGroupedColumnHeader(e.Source) && e.TryGetPosition(ResultsTreeGrid, out _))
        {
            e.Handled = OpenGroupedResultColumnMenu(e.Source, fromPointer: true);
        }
    }

    private TreeDataGridColumnHeader? GetGroupedHeader(object? origin) => origin is Control control &&
        (control as TreeDataGridColumnHeader ?? control.FindAncestorOfType<TreeDataGridColumnHeader>()) is { } header &&
        ReferenceEquals(header.FindAncestorOfType<TreeDataGrid>(), ResultsTreeGrid) ? header : null;

    private bool IsGroupedColumnHeader(object? origin) => GetGroupedHeader(origin) is not null;

    private string? GetGroupedColumnKey(object? origin) => GetGroupedHeader(origin) is { ColumnIndex: >= 0 and var index } header &&
        ResultsTreeGrid.Source?.Columns is { } columns && index < columns.Count && Equals(columns[index].Header, header.Header)
            ? columns[index].Tag as string : null;

    private bool OpenGroupedResultColumnMenu(object? origin, bool fromPointer)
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
        var activeColumn = GetGroupedColumnKey(origin);
        var history = runspace.ResultHistory;
        var fitSource = runspace.GroupedResultsTreeSource;
        var fitColumns = (IColumns?)fitSource?.Columns;
        var fitTargets = fitColumns?.Select((column, index) => (Column: column, Index: index))
            .Where(item => item.Column.Tag is string && (item.Column.CanUserResize ?? grid.CanUserResizeColumns))
            .Select(item => new GroupedColumnFitTarget(item.Index, item.Column, (string)item.Column.Tag!, item.Column.Width))
            .ToArray() ?? [];
        var fitActive = fitTargets.Where(target => target.Key == activeColumn).ToArray();
        var fitContext = _resultHeaderFocusRequest;
        var menu = new ContextMenu
        {
            Placement = fromPointer ? PlacementMode.Pointer : PlacementMode.TopEdgeAlignedLeft,
            MaxHeight = 360,
        };
        var moveLeft = CreateMoveAction("Move Column Left", right: false);
        var moveRight = CreateMoveAction("Move Column Right", right: true);
        var resetOrder = new MenuItem { Header = "Reset Column Order", StaysOpenOnClick = true };
        var fit = new MenuItem { Header = "Fit to Captured Values", StaysOpenOnClick = true };
        var fitAll = new MenuItem { Header = "Fit Visible Columns", StaysOpenOnClick = true };
        var resetWidths = new MenuItem { Header = "Reset Visible Column Widths", StaysOpenOnClick = true };
        var chooseColumns = new MenuItem { Header = "Choose Columns...", IsEnabled = !runspace.IsBusy };
        chooseColumns.Click += (_, _) =>
        {
            if (IsCurrent())
            {
                menu.Close();
                CloseResultsFind(restoreFocus: false);
                ResultColumnChooserButton.Flyout?.ShowAt(ResultColumnChooserButton);
            }
        };
        menu.Items.Add(chooseColumns);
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
        }
        var restore = new MenuItem { Header = "Show All Columns" };
        restore.Click += (_, _) =>
        {
            if (IsCurrent())
            {
                viewModel.ShowAllGroupedResultColumns(runspace);
            }
        };
        fit.Click += async (_, _) => await FitAsync(fitActive);
        fitAll.Click += async (_, _) => await FitAsync(fitTargets);
        resetWidths.Click += (_, _) =>
        {
            if (menu.IsOpen && IsCurrent() && CanFit(fitTargets) && fitSource is not null)
            {
                menu.Close();
                ++_capturedColumnFitRequest;
                if (IsCurrent() && CanFit(fitTargets))
                {
                    fitSource.Columns.SetColumnWidths(fitTargets.Select(target =>
                        (target.Index, RunspaceTabViewModel.DefaultResultColumnWidth(false, target.Index))).ToArray());
                }
            }
        };
        resetOrder.Click += (_, _) =>
        {
            if (IsCurrent())
            {
                menu.Close();
                ChangeGroupedColumnAndFollow(runspace, activeColumn, () => viewModel.ResetGroupedResultColumnOrder(runspace));
            }
        };
        var export = new MenuItem
        {
            Header = "Export Grouped Results as CSV...",
            IsEnabled = viewModel.ExportGroupedResultsCommand.CanExecute(null),
            StaysOpenOnClick = true
        };
        export.Click += async (_, _) =>
        {
            if (IsCurrent() && viewModel.ExportGroupedResultsCommand.CanExecute(null))
            {
                menu.Close();
                await viewModel.ExportGroupedResultsCommand.ExecuteAsync(null);
            }
        };
        menu.Items.Add(export);
        if (fitSource is not null && this.FindAncestorOfType<MainWindow>() is { } window)
        {
            var chart = new MenuItem
            {
                Header = "Chart Grouped Results...", StaysOpenOnClick = true,
                IsEnabled = viewModel.CanChartGroupedResults(runspace)
            };
            chart.Click += async (_, _) =>
            {
                var current = IsCurrent();
                menu.Close();
                if (current) await window.ShowResultChartAsync(runspace, fitSource);
            };
            menu.Items.Add(chart);
            var summary = new MenuItem
            {
                Header = "Summarize Grouped Results...", StaysOpenOnClick = true,
                IsEnabled = viewModel.CanSummarizeGroupedResults(runspace)
            };
            summary.Click += async (_, _) =>
            {
                var current = IsCurrent();
                menu.Close();
                if (current) await window.ShowResultSummaryAsync(runspace, fitSource);
            };
            menu.Items.Add(summary);
        }

        menu.Items.Add(new Separator());
        menu.Items.Add(fit);
        menu.Items.Add(fitAll);
        menu.Items.Add(resetWidths);
        menu.Items.Add(moveLeft);
        menu.Items.Add(moveRight);
        menu.Items.Add(resetOrder);
        menu.Items.Add(new Separator());
        menu.Items.Add(restore);
        if (choices.Count > 3)
        {
            // Keep the primary actions in the viewport even for very wide captures.
            var columns = new MenuItem { Header = "Column Visibility" };
            foreach (var (_, item) in choices) columns.Items.Add(item);
            menu.Items.Add(columns);
        }
        else
        {
            foreach (var (_, item) in choices) menu.Items.Add(item);
        }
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
            moveLeft.IsEnabled = activeColumn is not null && GetAdjacentGroupedColumn(runspace, activeColumn, right: false) is not null;
            moveRight.IsEnabled = activeColumn is not null && GetAdjacentGroupedColumn(runspace, activeColumn, right: true) is not null;
            resetOrder.IsEnabled = runspace.HasGroupedResultColumnOrder;
            fit.IsEnabled = CanFit(fitActive);
            fitAll.IsEnabled = CanFit(fitTargets);
            resetWidths.IsEnabled = fitAll.IsEnabled && fitTargets.Any(target =>
                target.Width != RunspaceTabViewModel.DefaultResultColumnWidth(false, target.Index));
        }

        bool CanFit(GroupedColumnFitTarget[] targets) => fitContext == _resultHeaderFocusRequest && !runspace.IsBusy &&
            runspace.VisibleResultRows.Count > 0 && ReferenceEquals(grid.Source, fitSource) && fitColumns is not null &&
            targets.Length > 0 && targets.All(target => target.IsCurrent(fitColumns));

        async Task FitAsync(GroupedColumnFitTarget[] targets)
        {
            if (menu.IsOpen && IsCurrent() && CanFit(targets) && fitSource is not null)
            {
                menu.Close();
                if (IsCurrent() && CanFit(targets))
                {
                    await FitGroupedColumnsAsync(runspace, history, fitSource, targets);
                }
            }
        }

        MenuItem CreateMoveAction(string caption, bool right)
        {
            var item = new MenuItem { Header = caption, StaysOpenOnClick = true };
            item.Click += (_, _) =>
            {
                if (IsCurrent() && activeColumn is not null && GetAdjacentGroupedColumn(runspace, activeColumn, right) is { } anchor)
                {
                    menu.Close();
                    ChangeGroupedColumnAndFollow(runspace, activeColumn,
                        () => viewModel.MoveGroupedResultColumn(runspace, activeColumn, anchor, after: right));
                }
            };
            return item;
        }

        bool IsCurrent() => ReferenceEquals(DataContext, viewModel) && IsActiveResultGrid(grid, runspace) &&
            ReferenceEquals(runspace.ResultHistory, history) && runspace.VisibleResultColumns.SequenceEqual(names);
    }

    private static string? GetAdjacentGroupedColumn(RunspaceTabViewModel runspace, string column, bool right)
    {
        var columns = runspace.GetDisplayedGroupedResultColumns();
        var index = Array.IndexOf(columns, column);
        var next = index + (right ? 1 : -1);
        return index >= 0 && next >= 0 && next < columns.Length ? columns[next] : null;
    }

    private void ChangeGroupedColumnAndFollow(RunspaceTabViewModel runspace, string? column, Func<bool> change)
    {
        var grid = ResultsTreeGrid;
        var top = TopLevel.GetTopLevel(grid);
        var focus = top?.FocusManager;
        var origin = focus?.GetFocusedElement();
        var history = runspace.ResultHistory;
        var request = ++_resultHeaderFocusRequest;
        if (!change() || column is null || top is null || focus is null || runspace.GroupedResultsTreeSource is not { } source)
        {
            return;
        }

        Dispatcher.UIThread.Post(() =>
        {
            var currentFocus = focus.GetFocusedElement();
            if (request != _resultHeaderFocusRequest || !IsActiveResultGrid(grid, runspace) ||
                !ReferenceEquals(runspace.ResultHistory, history) || !ReferenceEquals(grid.Source, source) ||
                !ReferenceEquals(TopLevel.GetTopLevel(grid), top) ||
                currentFocus is not null && currentFocus != origin && currentFocus != top ||
                grid.ColumnHeadersPresenter is not { } presenter || !ReferenceEquals(presenter.Items, source.Columns))
            {
                return;
            }

            for (var index = 0; index < source.Columns.Count; index++)
            {
                if (Equals(source.Columns[index].Tag, column))
                {
                    if (presenter.BringIntoView(index) is TreeDataGridColumnHeader header && GetGroupedColumnKey(header) == column)
                    {
                        header.Focus(NavigationMethod.Directional);
                    }
                    return;
                }
            }
        }, DispatcherPriority.Loaded);
    }
}
