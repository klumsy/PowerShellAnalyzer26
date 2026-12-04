using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Models.TreeDataGrid;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Data.Converters;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.Views;

public partial class RunspaceWorkspaceView
{
    private const double CompactResultsActionsWidth = 320;
    private long _groupChildRevealRequest;
    private ContextMenu? _resultRowMenu;

    private void OnResultsToolbarSizeChanged(object? sender, SizeChangedEventArgs e) =>
        ResultsExplorerToolbar.Classes.Set("compact-actions", e.NewSize.Width is > 0 and < CompactResultsActionsWidth);

    public static IValueConverter ResultColumnLabel { get; } = new FuncValueConverter<string, string>(
        key => key is null ? string.Empty : ResultTableColumn.Label(key));
    public static IValueConverter CompactResultColumnLabel { get; } = new FuncValueConverter<string, string>(
        key => key is null ? string.Empty : ResultTableColumn.Label(key, compact: true));

    private void ConfigureResultRowActions(TreeDataGrid grid)
    {
        grid.Focusable = true;
        grid.ContextRequested += OnResultRowContextRequested;
        grid.GotFocus += OnResultGridGotFocus;
        grid.AddHandler(KeyDownEvent, OnResultRowKeyDown, RoutingStrategies.Tunnel);
        KeyboardContextMenu.Attach(grid, origin =>
        {
            if (_resultRowMenu?.IsOpen == true || grid.ContextMenu?.IsOpen == true || _trackedRunspace is not { } runspace ||
                !IsCurrentResultActionGrid(grid, runspace) || grid.Source is not { } source ||
                FindResultActionRow(grid, origin, allowGridSelection: true) is not { } target)
                return null;
            var history = runspace.ResultHistory;
            var model = target.Row.Model;
            var batch = CaptureGroupedResultBatch(grid, target.Row);
            return () =>
            {
                if (IsCurrentResultActionGrid(grid, runspace) && ReferenceEquals(source, grid.Source) &&
                    ReferenceEquals(history, runspace.ResultHistory) &&
                    FindResultActionRow(grid, origin, allowGridSelection: true) is { } current &&
                    ReferenceEquals(current.Control, target.Control) && ReferenceEquals(current.Row.Model, model))
                {
                    var currentBatch = CaptureGroupedResultBatch(grid, current.Row);
                    if (batch is null ? currentBatch is null : currentBatch is not null &&
                        batch.Outputs.SequenceEqual(currentBatch.Outputs, ReferenceEqualityComparer.Instance))
                        OpenResultRowMenu(grid, runspace, current, origin, fromPointer: false);
                }
            };
        });
    }

    private void OnResultGridGotFocus(object? sender, FocusChangedEventArgs e)
    {
        if (sender is not TreeDataGrid grid || e.Source is not Control origin ||
            (!ReferenceEquals(origin, grid) && !grid.TryGetRow(origin, out _)) ||
            e.NavigationMethod is not (NavigationMethod.Tab or NavigationMethod.Directional) ||
            e.OldFocusedElement is Visual previous && (previous == grid || grid.IsVisualAncestorOf(previous)) ||
            _trackedRunspace is not { } runspace || grid.Rows is not { } rows ||
            grid.RowSelection?.SelectedItem is not { } selected)
        {
            return;
        }

        // Reveal on deliberate keyboard entry, not on result updates or selection restoration.
        Dispatcher.UIThread.Post(() =>
        {
            if (origin.IsFocused && IsActiveResultGrid(grid, runspace) && ReferenceEquals(grid.Rows, rows) &&
                ReferenceEquals(grid.RowSelection?.SelectedItem, selected) &&
                FindResultActionRow(grid, grid, allowGridSelection: true) is { } target)
            {
                target.Control.TryGetCell(0)?.Focus(NavigationMethod.Tab);
            }
        }, DispatcherPriority.Loaded);
    }

    private void OnResultRowContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        if (sender is not TreeDataGrid grid || _trackedRunspace is not { } runspace || !IsCurrentResultActionGrid(grid, runspace))
        {
            return;
        }

        if (e.TryGetPosition(grid, out _) && FindResultActionRow(grid, e.Source, allowGridSelection: false) is { } target)
        {
            e.Handled = true;
            OpenResultRowMenu(grid, runspace, target, e.Source, fromPointer: true);
        }
    }

    private async void OnResultRowKeyDown(object? sender, KeyEventArgs e)
    {
        if (ReferenceEquals(sender, HierarchicalResultsTreeGrid) &&
            e is { Key: Key.G, KeyModifiers: (KeyModifiers.Control | KeyModifiers.Shift) or (KeyModifiers.Meta | KeyModifiers.Shift) } &&
            e.Source is not (TextBox or TreeDataGridCell { IsEditing: true }) && TryToggleHierarchyOverview())
        {
            e.Handled = true;
            return;
        }

        if (ReferenceEquals(sender, HierarchicalResultsTreeGrid) && e is { Key: Key.Up, KeyModifiers: KeyModifiers.Alt } &&
            TryGoToHierarchyParent(e.Source))
        {
            e.Handled = true;
            return;
        }

        if (sender is TreeDataGrid childGrid && e is { Key: Key.Right, KeyModifiers: KeyModifiers.None } &&
            TryEnterResultChild(childGrid, e.Source as Control))
        {
            e.Handled = true;
            return;
        }

        var copy = e.Key == Key.C && e.KeyModifiers is KeyModifiers.Control or KeyModifiers.Meta;
        var copyCell = e.Key == Key.C &&
            e.KeyModifiers is (KeyModifiers.Control | KeyModifiers.Shift) or (KeyModifiers.Meta | KeyModifiers.Shift);
        var drill = e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.None;
        var mark = e.Key == Key.Space && e.KeyModifiers == KeyModifiers.None &&
            e.Source is not (Button or TextBox or TreeDataGridCell { IsEditing: true });
        if ((!copy && !copyCell && !drill && !mark) || sender is not TreeDataGrid grid ||
            _trackedRunspace is not { } runspace || !IsCurrentResultActionGrid(grid, runspace) ||
            FindResultActionRow(grid, e.Source, allowGridSelection: true) is not { } target)
        {
            return;
        }

        if (mark)
        {
            if (TryGetMarkableOutput(runspace, target.Row, out var index))
            {
                e.Handled = true;
                _viewModel?.TryChangeResultMark(runspace, index, !runspace.IsResultMarked(index));
            }
        }
        else if (copyCell)
        {
            e.Handled = true;
            if (FindResultClipboardCell(grid, target, e.Source) is { } cell)
            {
                await CopyCapturedRowTextAsync(cell.Text);
            }
        }
        else if (copy)
        {
            e.Handled = true;
            if (CaptureGroupedResultBatch(grid) is { } batch)
            {
                await CopyGroupedResultBatchAsync(batch);
            }
            else if (target.Row.Model is not HierarchicalResultNodeViewModel { IsContinuation: true })
            {
                await CopyCapturedRowTextAsync(CapturedRowClipboardText.Format(target.Row.Model!, grid.Source!));
            }
        }
        else if (GetResultRowDrillAction(grid, runspace, target.Row) is { } action)
        {
            e.Handled = true;
            action.Run();
        }
    }

    private bool TryEnterResultChild(TreeDataGrid grid, Control? origin)
    {
        if (origin is null || TopLevel.GetTopLevel(grid)?.FocusManager is not { } focus ||
            !ReferenceEquals(origin, focus.GetFocusedElement()) ||
            _trackedRunspace is not { } runspace || !IsCurrentResultActionGrid(grid, runspace) || grid.Source is not { } source ||
            grid.Rows is not { } rows || grid.RowsPresenter is not { } presenter ||
            grid.RowSelection is not { SelectedItem: { } parentModel } selection)
        {
            return false;
        }

        var parentPath = selection.SelectedIndex;
        var parentIndex = rows.ModelIndexToRowIndex(parentPath);
        if (parentIndex < 0 || parentIndex >= rows.Count || rows[parentIndex] is not IExpander { IsExpanded: true } parent ||
            !ReferenceEquals(rows[parentIndex].Model, parentModel) || (!ReferenceEquals(origin, grid) &&
                (origin is not (TreeDataGridCell or TreeDataGridRow) || !grid.TryGetRow(origin, out var focusedRow) ||
                 !ReferenceEquals(focusedRow.Rows, rows) || !ReferenceEquals(focusedRow.Model, parentModel))))
        {
            return false;
        }

        var childIndex = parentIndex + 1;
        if (childIndex >= rows.Count || rows[childIndex] is not IModelIndexableRow
            { Model: { } childModel, ModelIndexPath: var childPath } child ||
            !parentPath.IsParentOf(childPath) || childModel is HierarchicalResultNodeViewModel { IsPlaceholder: true })
        {
            // An expanded parent can still be waiting for its first real child.
            return true;
        }

        var column = origin is TreeDataGridCell originCell ? originCell.ColumnIndex : 0;
        var selectionChanged = false;
        void ObserveSelection(object? sender, EventArgs e) => selectionChanged = true;

        // Selection approval, realization and focus can all run callback code synchronously.
        selection.SelectionChanged += ObserveSelection;
        try
        {
            if (grid.QueryCancelSelection() || !IsCurrent(origin) ||
                presenter.BringIntoView(childIndex) is not TreeDataGridRow childRow ||
                !IsCurrent(origin) || !IsCurrentChild(childRow))
            {
                return true;
            }

            var sameColumn = childRow.TryGetCell(column);
            var target = CanFocus(sameColumn) ? sameColumn : childRow.CellsPresenter?.GetRealizedElements().FirstOrDefault(CanFocus);
            if (target is not null && target.Focus(NavigationMethod.Directional) && IsCurrent(target) &&
                IsCurrentChild(childRow) && grid.TryGetRow(target, out var targetRow) && ReferenceEquals(childRow, targetRow))
            {
                selection.SelectedIndex = childPath;
                if (ReferenceEquals(grid, ResultsTreeGrid) && runspace.ActiveResultGroupKeys.Count > 1 &&
                    presenter.FindAncestorOfType<ScrollContentPresenter>() is { } viewport &&
                    viewport.FindAncestorOfType<ScrollViewer>() is { } viewer)
                {
                    var request = ++_groupChildRevealRequest;
                    var offset = viewer.Offset;
                    // The selection summary can wrap after the synchronous reveal. Refit vertically
                    // after layout, without changing focus or a newer scroll/selection intent.
                    Dispatcher.UIThread.Post(() =>
                    {
                        if (request != _groupChildRevealRequest || !IsCurrentResultActionGrid(grid, runspace) ||
                            !ReferenceEquals(grid.Rows, rows) || !ReferenceEquals(grid.RowSelection, selection) ||
                            selection.SelectedIndex != childPath || !ReferenceEquals(selection.SelectedItem, childModel) ||
                            !ReferenceEquals(focus.GetFocusedElement(), target) || !IsCurrentChild(childRow) ||
                            viewer.Offset != offset || childRow.TranslatePoint(default, viewport) is not { } position)
                        {
                            return;
                        }

                        var delta = position.Y < 0 ? position.Y : position.Y + childRow.Bounds.Height - viewport.Bounds.Height;
                        if (position.Y < 0 || delta > 0)
                        {
                            viewer.Offset = new Vector(offset.X, offset.Y + delta);
                        }
                    }, DispatcherPriority.Loaded);
                }
            }

            return true;
        }
        finally
        {
            selection.SelectionChanged -= ObserveSelection;
        }

        bool IsCurrent(Control expectedFocus) => !selectionChanged && IsCurrentResultActionGrid(grid, runspace) &&
            ReferenceEquals(grid.Source, source) && ReferenceEquals(grid.Rows, rows) &&
            ReferenceEquals(grid.RowsPresenter, presenter) && ReferenceEquals(grid.RowSelection, selection) &&
            selection.SelectedIndex == parentPath && ReferenceEquals(selection.SelectedItem, parentModel) &&
            parent.IsExpanded && childIndex < rows.Count && ReferenceEquals(rows[parentIndex], parent) &&
            ReferenceEquals(rows[childIndex], child) && ReferenceEquals(focus.GetFocusedElement(), expectedFocus);

        bool IsCurrentChild(TreeDataGridRow row) => row is { IsEffectivelyVisible: true } && row.RowIndex == childIndex &&
            ReferenceEquals(row.Rows, rows) && ReferenceEquals(row.Model, childModel);

        static bool CanFocus(Control? control) => control is { Focusable: true, IsEffectivelyEnabled: true, IsEffectivelyVisible: true };
    }

    private static (TreeDataGridRow Control, IRow Row)? FindResultActionRow(
        TreeDataGrid grid, object? source, bool allowGridSelection)
    {
        if (!grid.IsEffectivelyVisible || grid.Rows is not { } rows)
        {
            return null;
        }

        grid.TryGetRow(source as Control, out var control);
        if (control is null && allowGridSelection && ReferenceEquals(source, grid) &&
            grid.RowSelection is { SelectedItem: { } selected } selection &&
            rows.ModelIndexToRowIndex(selection.SelectedIndex) is >= 0 and var index && index < rows.Count &&
            ReferenceEquals(rows[index].Model, selected))
        {
            control = grid.RowsPresenter?.BringIntoView(index) as TreeDataGridRow;
            if (!ReferenceEquals(grid.RowSelection?.SelectedItem, selected) || !ReferenceEquals(control?.Model, selected))
            {
                return null;
            }
        }

        // A virtualized control can still reference an old row while the source is being replaced.
        return control is { RowIndex: >= 0, IsEffectivelyVisible: true } && ReferenceEquals(grid.Rows, rows) &&
               ReferenceEquals(control.Rows, rows) &&
               control.RowIndex < rows.Count && rows[control.RowIndex] is { Model: not null } row &&
               ReferenceEquals(control.Model, row.Model) &&
               row.Model is not HierarchicalResultNodeViewModel { IsPlaceholder: true }
            ? (control, row)
            : null;
    }

    private static (int Index, IColumn Column, string Text)? FindResultClipboardCell(
        TreeDataGrid grid, (TreeDataGridRow Control, IRow Row) target, object? origin)
    {
        if (!grid.TryGetCell(origin as Control, out var cell) || cell.IsEditing ||
            cell.RowIndex != target.Control.RowIndex || grid.Source?.Columns is not { } columns ||
            cell.ColumnIndex >= columns.Count ||
            target.Control.TryGetCell(cell.ColumnIndex) is not TreeDataGridCell { IsEffectivelyVisible: true, Bounds.Width: > 0 } slot ||
            (!ReferenceEquals(slot, cell) && !slot.IsVisualAncestorOf(cell)))
        {
            return null;
        }

        var column = columns[cell.ColumnIndex];
        return CapturedRowClipboardText.FormatCell(target.Row.Model!, column.Tag as string, cell.ColumnIndex) is { } text
            ? (cell.ColumnIndex, column, text)
            : null;
    }

    private void OpenResultRowMenu(
        TreeDataGrid grid, RunspaceTabViewModel runspace, (TreeDataGridRow Control, IRow Row) target, object? origin, bool fromPointer)
    {
        if (_resultRowMenu?.IsOpen == true || grid.Source is not { } source || grid.Rows is not { } rows)
        {
            return;
        }

        var history = runspace.ResultHistory;
        var model = target.Row.Model!;
        var primary = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;
        var menu = new ContextMenu
        {
            Placement = fromPointer ? PlacementMode.Pointer : PlacementMode.Bottom,
        };
        var batch = CaptureGroupedResultBatch(grid, target.Row);
        if (batch is not null)
        {
            var copy = new MenuItem { Header = "Copy Selected Rows", InputGesture = new KeyGesture(Key.C, primary), StaysOpenOnClick = true };
            copy.Click += async (_, _) =>
            {
                var current = IsCurrent() && IsCurrentGroupedResultBatch(grid, runspace, batch);
                menu.Close();
                if (current) await CopyGroupedResultBatchAsync(batch);
            };
            menu.Items.Add(copy);
            var properties = new MenuItem { Header = "Properties for Selected Outputs...", StaysOpenOnClick = true,
                IsEnabled = batch.Outputs.Length <= ResultPropertyReview.MaximumOutputs && !runspace.IsBusy && !runspace.IsDebuggerStopped };
            properties.Click += async (_, _) =>
            {
                var current = IsCurrent();
                menu.Close();
                if (current) await ShowGroupedResultPropertiesAsync(grid, runspace, batch);
            };
            if (batch.Outputs.Length > ResultPropertyReview.MaximumOutputs)
                ToolTip.SetTip(properties, $"Select up to {ResultPropertyReview.MaximumOutputs} output rows to review together.");
            menu.Items.Add(properties);
            if (batch.Outputs.Length == 2)
                AddSelectedOutputComparison(menu, grid, runspace, batch, IsCurrent);
        }
        if (target.Row.Model is not HierarchicalResultNodeViewModel { IsContinuation: true })
        {
            AddCopyAction("Copy Row", CapturedRowClipboardText.Format(model, source), batch is null ? new KeyGesture(Key.C, primary) : null);
            if (FindResultClipboardCell(grid, target, origin) is { } cell)
            {
                AddCopyAction("Copy Cell", cell.Text, new KeyGesture(Key.C, primary | KeyModifiers.Shift),
                    () => cell.Index < source.Columns.Count && ReferenceEquals(source.Columns[cell.Index], cell.Column));
                if (ReferenceEquals(grid, ResultsTreeGrid) && model is ResultTreeNodeViewModel { Row: { } captured })
                    AddResultCellFilterActions(menu, runspace, captured, cell, IsCurrent);
            }
        }
        if (GetResultRowDrillAction(grid, runspace, target.Row) is { } action)
        {
            var drill = new MenuItem { Header = action.Label, InputGesture = new KeyGesture(Key.Enter), StaysOpenOnClick = true };
            drill.Click += (_, _) =>
            {
                if (IsCurrent())
                {
                    action.Run();
                }
                menu.Close();
            };
            menu.Items.Add(drill);
        }

        if (model is ResultTreeNodeViewModel or HierarchicalResultNodeViewModel { IsPlaceholder: false, IsContinuation: false } &&
            runspace.FindConsoleCommand(runspace.ResultsConsoleExecutionId) is { } command)
        {
            var showCommand = new MenuItem { Header = "Show Command in Console", StaysOpenOnClick = true };
            showCommand.Click += (_, _) =>
            {
                var isCurrent = IsCurrent() && runspace.ResultsConsoleExecutionId == command.ConsoleExecutionId;
                menu.Close();
                if (isCurrent) RevealProducingCommand(runspace, command);
            };
            menu.Items.Add(showCommand);
        }

        if (ReferenceEquals(grid, ResultsTreeGrid) && source is HierarchicalTreeDataGridSource<ResultTreeNodeViewModel> grouped &&
            target.Row is HierarchicalRow<ResultTreeNodeViewModel> branch && branch.Model.Children.Any(child => child.IsGroup))
        {
            AddBranchDisclosure("Expand group and subgroups", true, grouped, branch);
            AddBranchDisclosure("Collapse group and subgroups", false, grouped, branch);
        }

        if (ReferenceEquals(grid, HierarchicalResultsTreeGrid) &&
            target.Row is IModelIndexableRow { ModelIndexPath.Count: > 0 } indexed &&
            model is HierarchicalResultNodeViewModel { IsPlaceholder: false, IsContinuation: false } hierarchyNode &&
            source is HierarchicalTreeDataGridSource<HierarchicalResultNodeViewModel> hierarchy)
        {
            var originPath = indexed.ModelIndexPath;
            AddResultCollectionAction(menu, grid, runspace, originPath, hierarchyNode, IsCurrent);
            if (TryGetGroupedResultDestination(runspace, originPath[0], out var destination))
            {
                var reveal = new MenuItem { Header = "Reveal in Grouped Results", StaysOpenOnClick = true };
                reveal.Click += (_, _) =>
                {
                    var current = IsCurrent();
                    menu.Close();
                    if (current)
                    {
                        RevealInGroupedResults(runspace, hierarchy, originPath, hierarchyNode, destination, history);
                    }
                };
                menu.Items.Add(reveal);
            }
            else if (runspace.HasGroupedResultFilter)
            {
                menu.Items.Add(new MenuItem { Header = "Hidden by Grouped Filter", IsEnabled = false });
            }
            menu.Items.Add(HierarchyOverviewAction(runspace, hierarchy, () =>
            {
                var current = IsCurrent();
                menu.Close();
                return current;
            }));
        }

        if (TryGetMarkableOutput(runspace, target.Row, out var markIndex))
        {
            var marked = runspace.IsResultMarked(markIndex);
            var mark = new MenuItem { Header = marked ? "Unmark Output" : "Mark Output", StaysOpenOnClick = true };
            mark.Click += (_, _) =>
            {
                var current = IsCurrent();
                menu.Close();
                if (current && runspace.IsResultMarked(markIndex) == marked)
                    _viewModel?.TryChangeResultMark(runspace, markIndex, !marked);
            };
            menu.Items.Add(mark);
        }

        if (batch is { IsOverLimit: false } && CanStoreResultVariable(runspace, model))
        {
            var store = new MenuItem { Header = "Store Selected Outputs in Variable...", StaysOpenOnClick = true };
            store.Click += async (_, _) =>
            {
                var current = IsCurrent();
                menu.Close();
                if (current) await StoreGroupedResultBatchAsync(grid, runspace, batch);
            };
            menu.Items.Add(store);
        }

        if (batch is { IsOverLimit: false } && model is ResultTreeNodeViewModel { Row: not null } &&
            this.FindAncestorOfType<MainWindow>() is { DataContext: MainWindowViewModel batchOwner } batchWindow &&
            batchOwner.CanChartGroupedResults(runspace))
        {
            var visualize = new MenuItem { Header = "Visualize Selected Rows" };
            AddVisualization("Chart Selected Rows...", asChart: true);
            AddVisualization("Preview Selected Rows as HTML", asChart: false);
            menu.Items.Add(visualize);

            void AddVisualization(string label, bool asChart)
            {
                var item = new MenuItem { Header = label, StaysOpenOnClick = true };
                item.Click += async (_, _) =>
                {
                    var current = IsCurrent() && IsCurrentGroupedResultBatch(grid, runspace, batch);
                    menu.Close();
                    if (current) await VisualizeGroupedResultBatchAsync(batchWindow, grid, runspace, batch, asChart);
                };
                visualize.Items.Add(item);
            }
        }

        if (CanStoreResultVariable(runspace, model))
        {
            var store = new MenuItem
            {
                Header = model is ResultTreeNodeViewModel { IsGroup: true } ? "Store Group in Variable..." : "Store Result in Variable...",
                StaysOpenOnClick = true
            };
            store.Click += async (_, _) =>
            {
                var current = IsCurrent();
                menu.Close();
                if (current)
                    await ShowResultVariableAsync(grid, runspace, target.Row);
            };
            menu.Items.Add(store);
        }

        if (ReferenceEquals(grid, ResultsTreeGrid) && model is ResultTreeNodeViewModel { IsGroup: true } group &&
            source is HierarchicalTreeDataGridSource<ResultTreeNodeViewModel> groupSource &&
            this.FindAncestorOfType<MainWindow>() is { DataContext: MainWindowViewModel chartOwner } window &&
            chartOwner.CanChartGroupedResults(runspace))
        {
            var chart = new MenuItem { Header = "Chart This Group...", StaysOpenOnClick = true };
            chart.Click += async (_, _) =>
            {
                var current = IsCurrent();
                menu.Close();
                if (current) await window.ShowResultChartAsync(runspace, groupSource, group);
            };
            menu.Items.Add(chart);
            var report = new MenuItem { Header = "Preview This Group as HTML", StaysOpenOnClick = true };
            report.Click += async (_, _) =>
            {
                var current = IsCurrent();
                menu.Close();
                if (current) await window.ShowResultsHtmlAsync(runspace, groupSource, group);
            };
            menu.Items.Add(report);
            if (chartOwner.CanSummarizeGroupedResults(runspace))
            {
                var summary = new MenuItem { Header = "Summarize This Group...", StaysOpenOnClick = true };
                summary.Click += async (_, _) =>
                {
                    var current = IsCurrent();
                    menu.Close();
                    if (current) await window.ShowResultSummaryAsync(runspace, groupSource, group);
                };
                menu.Items.Add(summary);
            }
        }

        var find = new MenuItem { Header = "Find in Results", InputGesture = new KeyGesture(Key.F, primary), StaysOpenOnClick = true };
        find.Click += (_, _) =>
        {
            var canFind = IsCurrent();
            menu.Close();
            if (canFind && IsCurrentResultActionGrid(grid, runspace) && ReferenceEquals(runspace.ResultHistory, history) &&
                ReferenceEquals(grid.Source, source))
            {
                OpenResultsFind(runspace, grid);
            }
        };
        menu.Items.Add(find);

        if (menu.Items.Count > 0)
        {
            _resultRowMenu = menu;
            menu.Closed += (_, _) =>
            {
                if (ReferenceEquals(_resultRowMenu, menu))
                {
                    _resultRowMenu = null;
                }
                if (ReferenceEquals(target.Control.ContextMenu, menu))
                {
                    target.Control.ClearValue(ContextMenuProperty);
                }
            };
            target.Control.ContextMenu = menu;
            menu.Open(target.Control);
        }

        bool IsCurrent() => ReferenceEquals(_resultRowMenu, menu) && menu.IsOpen &&
            IsCurrentResultActionGrid(grid, runspace) && ReferenceEquals(runspace.ResultHistory, history) &&
            ReferenceEquals(grid.Source, source) && ReferenceEquals(grid.Rows, rows) &&
            FindResultActionRow(grid, target.Control, allowGridSelection: false) is { } current &&
            ReferenceEquals(current.Row.Model, model);

        void AddBranchDisclosure(string label, bool expand, HierarchicalTreeDataGridSource<ResultTreeNodeViewModel> grouped,
            HierarchicalRow<ResultTreeNodeViewModel> branch)
        {
            if (!CanChangeGroupDisclosure(branch.Model, expand))
            {
                return;
            }

            var item = new MenuItem { Header = label, StaysOpenOnClick = true };
            item.Click += (_, _) =>
            {
                var current = IsCurrent();
                menu.Close();
                if (current && ReferenceEquals(runspace.ResultHistory, history) &&
                    TryChangeGroupDisclosure(runspace, grouped, expand, branch) && !fromPointer)
                {
                    var focus = TopLevel.GetTopLevel(grid)?.FocusManager;
                    var request = ++_groupChildRevealRequest;
                    Dispatcher.UIThread.Post(() =>
                    {
                        if (request == _groupChildRevealRequest && IsCurrentResultActionGrid(grid, runspace) &&
                            ReferenceEquals(grid.Source, grouped) && ReferenceEquals(runspace.ResultHistory, history) &&
                            (focus?.GetFocusedElement() is null or TopLevel || grid.IsFocused) &&
                            rows.ModelIndexToRowIndex(branch.ModelIndexPath) is >= 0 and var index && index < rows.Count &&
                            ReferenceEquals(rows[index], branch) && grid.RowsPresenter?.BringIntoView(index) is TreeDataGridRow row &&
                            ReferenceEquals(row.Model, branch.Model))
                        {
                            row.TryGetCell(0)?.Focus(NavigationMethod.Tab);
                        }
                    }, DispatcherPriority.Loaded);
                }
            };
            menu.Items.Add(item);
        }

        void AddCopyAction(string label, string text, KeyGesture? gesture, Func<bool>? isCurrentColumn = null)
        {
            var item = new MenuItem { Header = label, InputGesture = gesture, StaysOpenOnClick = true };
            item.Click += async (_, _) =>
            {
                var copy = IsCurrent() && isCurrentColumn?.Invoke() != false ? CopyCapturedRowTextAsync(text) : Task.CompletedTask;
                menu.Close();
                await copy;
            };
            menu.Items.Add(item);
        }
    }

    private bool TryGetGroupedResultDestination(RunspaceTabViewModel runspace, int outputIndex,
        out GroupedResultDestination destination)
    {
        if (_viewModel is { } owner && runspace.GroupedResultsTreeSource is { } source &&
            owner.TryGetGroupedOutputPath(source, outputIndex, out var path) &&
            source.TryGetModelAt(path, out var node) && node.Row?.OutputIndex == outputIndex)
        {
            destination = new(source, path, node);
            return true;
        }
        destination = default;
        return false;
    }

    private void RevealInGroupedResults(RunspaceTabViewModel runspace,
        HierarchicalTreeDataGridSource<HierarchicalResultNodeViewModel> hierarchy, IndexPath originPath,
        HierarchicalResultNodeViewModel origin, GroupedResultDestination destination, CancellationTokenSource history)
    {
        var grid = ResultsTreeGrid;
        var from = HierarchicalResultsTreeGrid;
        if (!IsCurrentOriginAndDestination() ||
            destination.Source.RowSelection is not { } selection || hierarchy.RowSelection is not { } hierarchySelection)
        {
            return;
        }
        var priorSelection = selection.SelectedIndex;
        var priorHierarchySelection = hierarchySelection.SelectedIndex;
        var focus = TopLevel.GetTopLevel(from)?.FocusManager;
        var focusOrigin = focus?.GetFocusedElement();
        var selectionChanged = false;
        void ObserveSelection(object? sender, EventArgs e) => selectionChanged = true;

        selection.SelectionChanged += ObserveSelection;
        hierarchySelection.SelectionChanged += ObserveSelection;
        try
        {
            if (!OwnsHandoff() || grid.QueryCancelSelection() || !OwnsHandoff())
            {
                return;
            }

            // Do not expand siblings or touch another projection if a row callback replaces it.
            for (var depth = 1; depth < destination.Path.Count; depth++)
            {
                destination.Source.Expand(destination.Path.Slice(0, depth));
                if (!OwnsHandoff())
                {
                    return;
                }
            }
        }
        finally
        {
            selection.SelectionChanged -= ObserveSelection;
            hierarchySelection.SelectionChanged -= ObserveSelection;
        }

        selection.SelectedIndex = destination.Path;
        if (!IsCurrentOriginAndDestination() || !ReferenceEquals(selection.SelectedItem, destination.Node) ||
            hierarchySelection.SelectedIndex != priorHierarchySelection || !ReferenceEquals(focus?.GetFocusedElement(), focusOrigin))
        {
            return;
        }
        runspace.IsHierarchicalResultsMode = false;
        var request = ++_groupChildRevealRequest;

        Dispatcher.UIThread.Post(() =>
        {
            if (CanFocusDestination() && destination.Source.Rows.ModelIndexToRowIndex(destination.Path) is >= 0 and var index &&
                grid.RowsPresenter?.BringIntoView(index) is TreeDataGridRow row && CanFocusDestination() &&
                ReferenceEquals(row.Model, destination.Node))
            {
                row.TryGetCell(0)?.Focus(NavigationMethod.Tab);
            }
        }, DispatcherPriority.Loaded);

        bool CanFocusDestination() => request == _groupChildRevealRequest && IsCurrentResultActionGrid(grid, runspace) &&
            ReferenceEquals(runspace.ResultHistory, history) && ReferenceEquals(grid.Source, destination.Source) &&
            ReferenceEquals(selection.SelectedItem, destination.Node) &&
            (focus?.GetFocusedElement() is null or TopLevel ||
                focus.GetFocusedElement() is Visual visual && (visual == from || from.IsVisualAncestorOf(visual)));

        bool OwnsHandoff() => !selectionChanged && IsCurrentOriginAndDestination() && selection.SelectedIndex == priorSelection &&
            hierarchySelection.SelectedIndex == priorHierarchySelection && ReferenceEquals(focus?.GetFocusedElement(), focusOrigin);

        bool IsCurrentOriginAndDestination() => IsCurrentResultActionGrid(from, runspace) &&
            ReferenceEquals(runspace.ResultHistory, history) && ReferenceEquals(from.Source, hierarchy) &&
            hierarchy.TryGetModelAt(originPath, out var currentOrigin) && ReferenceEquals(currentOrigin, origin) &&
            TryGetGroupedResultDestination(runspace, originPath[0], out var current) && current == destination;
    }

    private readonly record struct GroupedResultDestination(
        HierarchicalTreeDataGridSource<ResultTreeNodeViewModel> Source, IndexPath Path, ResultTreeNodeViewModel Node);

    private void InvalidateResultRowActions()
    {
        CancelResultCellFilter();
        var menu = _resultRowMenu;
        _resultRowMenu = null;
        menu?.Close();
    }

    private bool IsCurrentResultActionGrid(TreeDataGrid grid, RunspaceTabViewModel runspace) =>
        IsActiveResultGrid(grid, runspace) && ReferenceEquals(_viewModel?.SelectedRunspace, runspace) &&
        runspace.SelectedWorkspaceTab == RunspaceWorkspaceTab.ResultsExplorer &&
        (ReferenceEquals(grid, ResultsTreeGrid) && runspace.ShowGroupedResults && ReferenceEquals(grid.Source, runspace.GroupedResultsTreeSource) ||
         ReferenceEquals(grid, HierarchicalResultsTreeGrid) && runspace.ShowHierarchicalResults &&
         ReferenceEquals(grid.Source, runspace.HierarchicalResultsTreeSource));

    private (string Label, Action Run)? GetResultRowDrillAction(TreeDataGrid grid, RunspaceTabViewModel runspace, IRow row)
    {
        if (row is IModelIndexableRow page && row.Model is HierarchicalResultNodeViewModel { IsContinuation: true, IsLoadingPage: false } next)
        {
            return ("Load more", () => _ = LoadHierarchyPageAsync(grid, runspace, page.ModelIndexPath, next));
        }

        if (row.Model is ResultTreeNodeViewModel { Row: { } result } &&
            runspace.HierarchicalResultsTreeSource is { } hierarchy &&
            hierarchy.TryGetModelAt(new IndexPath(result.OutputIndex), out var root))
        {
            return ("Open in Hierarchy", () => OpenResultInHierarchy(runspace, new IndexPath(result.OutputIndex), root));
        }

        if (row is IExpander { ShowExpander: true } expander && row is IModelIndexableRow indexed &&
            grid.Rows is { } rows)
        {
            var path = indexed.ModelIndexPath;
            var expand = !expander.IsExpanded;
            var label = row.Model is ResultTreeNodeViewModel ? "Group" : "Value";
            return ($"{(expand ? "Expand" : "Collapse")} {label}", () =>
            {
                if (IsActiveResultGrid(grid, runspace) && ReferenceEquals(rows, grid.Rows) &&
                    rows.ModelIndexToRowIndex(path) is >= 0 and var rowIndex && ReferenceEquals(rows[rowIndex], row))
                {
                    expander.IsExpanded = expand;
                }
            });
        }

        return null;
    }

    private async void OnHierarchyLoadMoreClick(object? sender, RoutedEventArgs e)
    {
        var grid = HierarchicalResultsTreeGrid;
        if (_trackedRunspace is { } runspace && FindResultActionRow(grid, sender, allowGridSelection: false) is { Row: IModelIndexableRow page } target &&
            target.Row.Model is HierarchicalResultNodeViewModel { IsContinuation: true } next)
        {
            e.Handled = true;
            await LoadHierarchyPageAsync(grid, runspace, page.ModelIndexPath, next);
        }
    }

    private async Task LoadHierarchyPageAsync(TreeDataGrid grid, RunspaceTabViewModel runspace, IndexPath path,
        HierarchicalResultNodeViewModel next)
    {
        if (!IsActiveResultGrid(grid, runspace) || DataContext is not MainWindowViewModel viewModel || grid.Rows is not { } rows)
        {
            return;
        }

        var focus = TopLevel.GetTopLevel(grid)?.FocusManager;
        var priorFocus = focus?.GetFocusedElement();
        var focusedPage = priorFocus is Control origin && grid.TryGetRow(origin, out var priorRow) && ReferenceEquals(priorRow.Model, next);
        var successor = await viewModel.LoadNextHierarchyPageAsync(runspace, path, next);
        if (focusedPage && successor is not null && ReferenceEquals(grid.Rows, rows) && IsActiveResultGrid(grid, runspace) &&
            ReferenceEquals(grid.RowSelection?.SelectedItem, successor) &&
            (ReferenceEquals(focus?.GetFocusedElement(), priorFocus) || focus?.GetFocusedElement() is null or TopLevel) &&
            rows.ModelIndexToRowIndex(path) is >= 0 and var index &&
            grid.RowsPresenter?.BringIntoView(index) is TreeDataGridRow row && ReferenceEquals(row.Model, successor))
        {
            row.TryGetCell(0)?.Focus();
        }
    }

    private void OpenResultInHierarchy(RunspaceTabViewModel runspace, IndexPath path, HierarchicalResultNodeViewModel expected)
    {
        if (!IsActiveResultGrid(ResultsTreeGrid, runspace) ||
            runspace.HierarchicalResultsTreeSource is not { RowSelection: { } selection } source ||
            !source.TryGetModelAt(path, out var root) || !ReferenceEquals(root, expected))
        {
            return;
        }

        source.Expand(path);
        selection.SelectedIndex = path;
        runspace.IsHierarchicalResultsMode = true;

        // Wait for the visible grid and popup focus restoration before focusing the destination row.
        Dispatcher.UIThread.Post(() =>
        {
            var grid = HierarchicalResultsTreeGrid;
            if (IsActiveResultGrid(grid, runspace) && ReferenceEquals(grid.Source, source) &&
                ReferenceEquals(selection.SelectedItem, expected))
            {
                var index = source.Rows.ModelIndexToRowIndex(path);
                if (grid.RowsPresenter?.BringIntoView(index) is not TreeDataGridRow row ||
                    row.TryGetCell(0)?.Focus() != true)
                {
                    grid.Focus();
                }
            }
        }, DispatcherPriority.Loaded);
    }

    private bool IsActiveResultGrid(TreeDataGrid grid, RunspaceTabViewModel runspace) =>
        ReferenceEquals(_trackedRunspace, runspace) && grid.IsEffectivelyVisible;

    private async Task CopyCapturedRowTextAsync(string text)
    {
        if (TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
        {
            await clipboard.SetTextAsync(text);
        }
    }
}
