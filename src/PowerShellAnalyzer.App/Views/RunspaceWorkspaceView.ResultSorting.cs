using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.Views;

public partial class RunspaceWorkspaceView
{
    private RunspaceTabViewModel? _resultSortOwner;
    private CancellationTokenSource? _resultSortHistory;
    private bool _refreshingResultSortFlyout;
    private long _resultHeaderFocusRequest;

    private void ConfigureResultSortHeaders()
    {
        ResultsTreeGrid.TemplateApplied += (_, e) =>
        {
            if (e.NameScope.Find("PART_HeaderScrollViewer") is ScrollViewer viewer)
            {
                // Override the template binding only on the header viewer. Row focus keeps its normal behavior.
                viewer.BringIntoViewOnFocusChange = false;
            }
        };
        ResultsTreeGrid.AddHandler(Button.ClickEvent, OnResultSortHeaderClick);
        ResultsTreeGrid.AddHandler(GotFocusEvent, OnGroupedResultHeaderGotFocus, RoutingStrategies.Bubble, handledEventsToo: true);
    }

    private void OnGroupedResultHeaderGotFocus(object? sender, FocusChangedEventArgs e)
    {
        // Shift-click sorting and its focus handoff must leave the user's horizontal scroll alone.
        if (e.Source is Control origin && IsGroupedColumnHeader(origin) &&
            !(e.NavigationMethod == NavigationMethod.Pointer && e.KeyModifiers.HasFlag(KeyModifiers.Shift)))
        {
            origin.BringIntoView();
        }
    }

    private void OnResultSortHeaderClick(object? sender, RoutedEventArgs e)
    {
        if (e.Source is TreeDataGridColumnHeader
            {
                PointerClickModifiers: KeyModifiers.Shift,
                Header: string label,
                ColumnIndex: >= 0 and var index
            } header &&
            _trackedRunspace is { } runspace && IsActiveResultGrid(ResultsTreeGrid, runspace) &&
            runspace.GroupedResultsTreeSource is { Columns: { } columns } source &&
            ReferenceEquals(ResultsTreeGrid.Source, source) && index < columns.Count &&
            Equals(columns[index].Header, label) && columns[index].Tag is string column)
        {
            e.Handled = true;
            SortFromResultHeader(runspace, source, header, column, index);
        }
    }

    private async void SortFromResultHeader(RunspaceTabViewModel runspace, ITreeDataGridSource prior,
        TreeDataGridColumnHeader header, string column, int index)
    {
        var grid = ResultsTreeGrid;
        var request = ++_resultHeaderFocusRequest;
        if (TopLevel.GetTopLevel(grid) is not { FocusManager: { } focus } topLevel ||
            !header.IsKeyboardFocusWithin || focus.GetFocusedElement() is not { } origin)
        {
            runspace.AddOrReverseResultSort(column);
            return;
        }

        var history = runspace.ResultHistory;
        var newerFocus = false;
        void ObserveFocus(object? sender, FocusChangedEventArgs e)
        {
            // Dropping a recycled header can leave focus on the window itself.
            if (!ReferenceEquals(e.Source, topLevel) || e.NavigationMethod != NavigationMethod.Unspecified)
            {
                newerFocus = true;
            }
        }

        topLevel.AddHandler(GotFocusEvent, ObserveFocus, RoutingStrategies.Bubble, handledEventsToo: true);
        var queued = false;
        try
        {
            runspace.AddOrReverseResultSort(column);
            var requestedSort = runspace.ActiveResultSort;
            if (ReferenceEquals(runspace.GroupedResultsTreeSource, prior) && runspace.IsGroupedResultsUpdating)
            {
                var published = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                void ObserveLayout(object? sender, PropertyChangedEventArgs args)
                {
                    if (!runspace.ActiveResultSort.SequenceEqual(requestedSort) ||
                        runspace.SelectedWorkspaceTab != RunspaceWorkspaceTab.ResultsExplorer || !runspace.ShowGroupedResults)
                        published.TrySetResult(false);
                    else if (!ReferenceEquals(runspace.GroupedResultsTreeSource, prior) || !runspace.IsGroupedResultsUpdating)
                        published.TrySetResult(true);
                }

                runspace.PropertyChanged += ObserveLayout;
                using var retirement = history.Token.Register(() => published.TrySetResult(false));
                try { if (!await published.Task) return; }
                finally { runspace.PropertyChanged -= ObserveLayout; }
            }
            if (runspace.GroupedResultsTreeSource is { } next && !ReferenceEquals(next, prior))
            {
                Dispatcher.UIThread.Post(() =>
                {
                    topLevel.RemoveHandler(GotFocusEvent, ObserveFocus);
                    var currentFocus = focus.GetFocusedElement();
                    if (newerFocus || request != _resultHeaderFocusRequest || !runspace.ActiveResultSort.SequenceEqual(requestedSort) ||
                        !IsActiveResultGrid(grid, runspace) ||
                        !ReferenceEquals(TopLevel.GetTopLevel(grid), topLevel) || !ReferenceEquals(runspace.ResultHistory, history) ||
                        !ReferenceEquals(grid.Source, next) || !ReferenceEquals(runspace.GroupedResultsTreeSource, next) ||
                        (currentFocus is not null && !ReferenceEquals(currentFocus, origin) && !ReferenceEquals(currentFocus, topLevel)))
                    {
                        return;
                    }
                    if (grid.ColumnHeadersPresenter is not { } presenter || !ReferenceEquals(presenter.Items, next.Columns) ||
                        presenter.TryGetElement(index) is not TreeDataGridColumnHeader { IsEffectivelyVisible: true,
                            Bounds.Width: > 0, Bounds.Height: > 0 } target ||
                        target.ColumnIndex != index || index >= next.Columns.Count ||
                        !Equals(next.Columns[index].Tag, column) || !Equals(target.Header, next.Columns[index].Header) ||
                        presenter.FindAncestorOfType<ScrollViewer>() is not { } viewer ||
                        target.TranslatePoint(default, viewer) is not { } point ||
                        point.X >= viewer.Viewport.Width || point.X + target.Bounds.Width <= 0)
                    {
                        return;
                    }

                    target.Focus(NavigationMethod.Pointer, KeyModifiers.Shift);
                }, DispatcherPriority.Loaded);
                queued = true;
            }
        }
        finally
        {
            if (!queued)
            {
                topLevel.RemoveHandler(GotFocusEvent, ObserveFocus);
            }
        }
    }

    private RunspaceTabViewModel? CurrentSortOwner =>
        _resultSortOwner is { } owner && ReferenceEquals(owner.ResultHistory, _resultSortHistory) &&
        owner.SelectedWorkspaceTab == RunspaceWorkspaceTab.ResultsExplorer && owner.ShowGroupedResults &&
        IsActiveResultGrid(ResultsTreeGrid, owner) ? owner : null;

    private void OnResultSortOpening(object? sender, EventArgs e)
    {
        _resultSortOwner = _trackedRunspace;
        _resultSortHistory = _trackedRunspace?.ResultHistory;
        if (CurrentSortOwner is null && e is CancelEventArgs cancel)
        {
            cancel.Cancel = true;
            _resultSortOwner = null;
            _resultSortHistory = null;
            return;
        }
        RefreshResultSortFlyout(resetDraft: true);
    }

    private void OnResultSortOpened(object? sender, EventArgs e) => FocusSelectedResultSortKey();

    private void OnResultSortClosed(object? sender, EventArgs e)
    {
        _resultSortOwner = null;
        _resultSortHistory = null;
    }

    private void RefreshResultSortFlyout(string? preferredSelection = null, bool resetDraft = false)
    {
        if (CurrentSortOwner is not { } owner)
        {
            ResultSortKeysButton.Flyout?.Hide();
            return;
        }

        var keys = owner.ActiveResultSort;
        var priority = resetDraft ? 0 : ResultSortKeyList.SelectedIndex;
        var add = resetDraft ? null : ResultThenByComboBox.SelectedItem as string;
        _refreshingResultSortFlyout = true;
        try
        {
            var labels = keys.Select((key, index) => $"{index + 1}. {ResultTableColumn.Label(key.Column)}  ({Direction(key)})").ToArray();
            if (!ResultSortKeyList.Items.Cast<string>().SequenceEqual(labels))
            {
                ResultSortKeyList.ItemsSource = labels;
            }
            ResultSortKeyList.SelectedIndex = preferredSelection is null
                ? Math.Clamp(priority, 0, keys.Count - 1)
                : Math.Max(0, Array.FindIndex(keys.ToArray(), key => key.Column == preferredSelection));

            var used = keys.Select(key => key.Column).ToHashSet(StringComparer.Ordinal);
            var available = owner.ResultSortColumns.Where(column => !used.Contains(column)).ToArray();
            if (!ResultThenByComboBox.Items.Cast<string>().SequenceEqual(available))
            {
                ResultThenByComboBox.ItemsSource = available;
            }
            ResultThenByComboBox.SelectedItem = available.Contains(add) ? add : null;
            ResultThenByComboBox.IsEnabled = available.Length > 0;
        }
        finally
        {
            _refreshingResultSortFlyout = false;
        }
        UpdateResultSortButtons();
    }

    private void OnResultSortSelectionChanged(object? sender, SelectionChangedEventArgs e) => UpdateResultSortButtons();

    private void UpdateResultSortButtons()
    {
        if (_refreshingResultSortFlyout || CurrentSortOwner is not { } owner)
        {
            return;
        }

        var index = ResultSortKeyList.SelectedIndex;
        var count = owner.ActiveResultSort.Count;
        var hasSelection = index >= 0 && index < count;
        ResultSortKeyDirection.IsEnabled = hasSelection;
        ResultSortKeyDirection.Content = hasSelection ? Direction(owner.ActiveResultSort[index]) : "Asc";
        ResultSortKeyUp.IsEnabled = hasSelection && index > 0;
        ResultSortKeyDown.IsEnabled = hasSelection && index < count - 1;
        ResultSortKeyRemove.IsEnabled = hasSelection && count > 1;
        ResultSortClearSecondary.IsEnabled = count > 1;
        ResultSortKeyAdd.IsEnabled = ResultThenByComboBox.SelectedItem is string;
    }

    private static string Direction(ResultSortCriterion key) => key.Descending ? "Desc" : "Asc";

    private void FocusSelectedResultSortKey()
    {
        var owner = CurrentSortOwner;
        Dispatcher.UIThread.Post(() =>
        {
            if (owner is not null && ReferenceEquals(owner, CurrentSortOwner) &&
                ResultSortKeysButton.Flyout?.IsOpen == true && ResultSortKeyList.SelectedIndex is >= 0 and var index)
            {
                ResultSortKeyList.ScrollIntoView(index);
                (ResultSortKeyList.ContainerFromIndex(index) ?? ResultSortKeyList).Focus(NavigationMethod.Tab);
            }
        }, DispatcherPriority.Loaded);
    }

    private void OnResultSortAddClick(object? sender, RoutedEventArgs e)
    {
        if (CurrentSortOwner is { } owner && ResultThenByComboBox.SelectedItem is string column)
        {
            owner.SetResultSort([.. owner.ActiveResultSort, new(column)]);
            RefreshResultSortFlyout(column);
            if (ResultThenByComboBox.IsEnabled)
            {
                ResultThenByComboBox.Focus();
            }
            else
            {
                FocusSelectedResultSortKey();
            }
        }
    }

    private void OnResultSortDirectionClick(object? sender, RoutedEventArgs e) =>
        ChangeSelectedSortKey((keys, index) =>
        {
            keys[index] = keys[index] with { Descending = !keys[index].Descending };
            return keys[index].Column;
        });

    private void OnResultSortMoveClick(object? sender, RoutedEventArgs e) =>
        ChangeSelectedSortKey((keys, index) =>
        {
            var destination = ReferenceEquals(sender, ResultSortKeyUp) ? index - 1 : index + 1;
            if (destination < 0 || destination >= keys.Count)
            {
                return keys[index].Column;
            }

            (keys[destination], keys[index]) = (keys[index], keys[destination]);
            return keys[destination].Column;
        }, focusList: true);

    private void OnResultSortRemoveClick(object? sender, RoutedEventArgs e) =>
        ChangeSelectedSortKey((keys, index) =>
        {
            if (keys.Count > 1)
            {
                keys.RemoveAt(index);
            }
            return keys[Math.Min(index, keys.Count - 1)].Column;
        }, focusList: true);

    private void OnResultSortClearClick(object? sender, RoutedEventArgs e) =>
        ChangeSelectedSortKey((keys, _) =>
        {
            keys.RemoveRange(1, keys.Count - 1);
            return keys[0].Column;
        }, focusList: true);

    private void ChangeSelectedSortKey(Func<List<ResultSortCriterion>, int, string> change, bool focusList = false)
    {
        if (CurrentSortOwner is { } owner && ResultSortKeyList.SelectedIndex is >= 0 and var index &&
            index < owner.ActiveResultSort.Count)
        {
            var keys = owner.ActiveResultSort.ToList();
            var selection = change(keys, index);
            owner.SetResultSort(keys);
            RefreshResultSortFlyout(selection);
            if (focusList)
            {
                FocusSelectedResultSortKey();
            }
        }
    }
}
