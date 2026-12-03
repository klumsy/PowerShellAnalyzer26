using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Models.TreeDataGrid;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.Views;

public partial class RunspaceWorkspaceView
{
    private RunspaceTabViewModel? _resultGroupOwner;
    private CancellationTokenSource? _resultGroupHistory;
    private bool _refreshingResultGroupFlyout;
    private long _resultGroupFocusVersion;
    private bool _openingResultGroupOrder;

    private void ConfigureResultGroupFocus() => ResultGroupFlyoutContent.AddHandler(GotFocusEvent,
        (_, _) => _resultGroupFocusVersion++, RoutingStrategies.Bubble, handledEventsToo: true);

    private RunspaceTabViewModel? CurrentResultGroupOwner =>
        _resultGroupOwner is { } owner && ReferenceEquals(owner.ResultHistory, _resultGroupHistory) &&
        owner.SelectedWorkspaceTab == RunspaceWorkspaceTab.ResultsExplorer && owner.ShowGroupedResults &&
        IsActiveResultGrid(ResultsTreeGrid, owner) ? owner : null;

    private void OnResultGroupOpening(object? sender, EventArgs e)
    {
        _resultGroupOwner = _trackedRunspace;
        _resultGroupHistory = _trackedRunspace?.ResultHistory;
        if (CurrentResultGroupOwner is null)
        {
            OnResultGroupClosed(sender, e);
            if (e is CancelEventArgs cancel)
            {
                cancel.Cancel = true;
            }
            return;
        }

        RefreshResultGroupFlyout(resetDraft: true);
    }

    private void OnResultGroupOpened(object? sender, EventArgs e) => FocusSelectedResultGroupKey();

    private void OnResultGroupClosed(object? sender, EventArgs e)
    {
        _resultGroupOwner = null;
        _resultGroupHistory = null;
        _resultGroupFocusVersion++;
    }

    private void RefreshResultGroupFlyout(string? select = null, bool resetDraft = false)
    {
        if (CurrentResultGroupOwner is not { } owner)
        {
            ResultGroupKeysButton.Flyout?.Hide();
            return;
        }

        var keys = owner.AuthoredResultGroupKeys;
        var priority = resetDraft ? 0 : ResultGroupKeyList.SelectedIndex;
        var draft = resetDraft ? null : ResultThenGroupByComboBox.SelectedItem as string;
        _refreshingResultGroupFlyout = true;
        try
        {
            var labels = keys.Select((key, index) => $"{index + 1}. {ResultTableColumn.Label(key)}" +
                (owner.ResultGroupingOptions.Contains(key) ? "" : " (not in this output)")).ToArray();
            if (!ResultGroupKeyList.Items.Cast<string>().SequenceEqual(labels))
            {
                ResultGroupKeyList.ItemsSource = labels;
            }
            ResultGroupKeyList.SelectedIndex = keys.Count == 0 ? -1 : select is null
                ? Math.Clamp(priority, 0, keys.Count - 1)
                : Math.Max(0, Array.IndexOf(keys.ToArray(), select));

            var available = owner.ResultGroupingOptions.Where(key =>
                key != RunspaceTabViewModel.NoResultGrouping && !keys.Contains(key)).ToArray();
            if (!ResultThenGroupByComboBox.Items.Cast<string>().SequenceEqual(available))
            {
                ResultThenGroupByComboBox.ItemsSource = available;
            }
            ResultThenGroupByComboBox.SelectedItem = available.Contains(draft) ? draft : null;
            ResultThenGroupByComboBox.IsEnabled = available.Length > 0 && keys.Count < RunspaceTabViewModel.MaxResultGroupKeys;
        }
        finally
        {
            _refreshingResultGroupFlyout = false;
        }
        UpdateResultGroupButtons();
    }

    private void OnResultGroupSelectionChanged(object? sender, SelectionChangedEventArgs e) => UpdateResultGroupButtons();

    private void UpdateResultGroupButtons()
    {
        if (_refreshingResultGroupFlyout || CurrentResultGroupOwner is not { } owner)
        {
            return;
        }

        var index = ResultGroupKeyList.SelectedIndex;
        var count = owner.AuthoredResultGroupKeys.Count;
        ResultGroupKeyUp.IsEnabled = index > 0 && index < count;
        ResultGroupKeyDown.IsEnabled = index >= 0 && index < count - 1;
        ResultGroupKeyRemove.IsEnabled = index >= 0 && index < count;
        ResultGroupClearSecondary.IsEnabled = count > 1;
        ResultGroupKeyAdd.IsEnabled = ResultThenGroupByComboBox.IsEnabled && ResultThenGroupByComboBox.SelectedItem is string;
        ResultGroupOrderButton.IsEnabled = count > 0 && _viewModel?.CanFilterGroupedResults(owner) == true;
        ToolTip.SetTip(ResultGroupOrderButton, owner.GroupOrder?.Description ?? "Group key (default)");
        var roots = owner.GroupedResultsTreeSource?.Items;
        ResultExpandAllGroups.IsEnabled = roots?.Any(node => CanChangeGroupDisclosure(node, true)) == true;
        ResultCollapseAllGroups.IsEnabled = roots?.Any(node => CanChangeGroupDisclosure(node, false)) == true;
    }

    private async void OnResultGroupOrderClick(object? sender, RoutedEventArgs e)
    {
        if (_openingResultGroupOrder || CurrentResultGroupOwner is not { CachedResultProjection: { } table } owner ||
            !owner.IsResultGroupingActive || _viewModel is not { } vm || !vm.CanFilterGroupedResults(owner) ||
            TopLevel.GetTopLevel(this) is not Window window) return;

        var history = owner.ResultHistory;
        var token = history.Token;
        var source = owner.GroupedResultsTreeSource;
        var original = owner.GroupOrder;
        _openingResultGroupOrder = true;
        ResultGroupKeysButton.Flyout?.Hide();
        try
        {
            var measures = await Task.Run(() =>
            {
                var found = new HashSet<string>(StringComparer.Ordinal);
                foreach (var row in table.Rows)
                {
                    token.ThrowIfCancellationRequested();
                    found.UnionWith(row.CapturedNumericColumns);
                }
                return table.Columns.Where(found.Contains).Select(key => new ResultSummaryColumn(key, ResultTableColumn.Label(key))).ToArray();
            }, token);
            if (!IsCurrent()) return;
            var review = new ResultGroupOrderWindow(original, measures);
            if (await review.ShowDialog<bool>(window) && IsCurrent()) owner.GroupOrder = review.Order;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally { _openingResultGroupOrder = false; }

        bool IsCurrent() => window.IsVisible && ReferenceEquals(_trackedRunspace, owner) && ReferenceEquals(owner.ResultHistory, history) &&
            !history.IsCancellationRequested && ReferenceEquals(owner.GroupedResultsTreeSource, source) &&
            ReferenceEquals(owner.CachedResultProjection, table) && owner.GroupOrder == original &&
            owner.IsResultGroupingActive && vm.CanFilterGroupedResults(owner);
    }

    private void OnResultGroupDisclosureClick(object? sender, RoutedEventArgs e)
    {
        if (CurrentResultGroupOwner is not { } owner || owner.GroupedResultsTreeSource is not { } source ||
            sender is not Button { IsEnabled: true } button)
        {
            return;
        }

        var history = owner.ResultHistory;
        var focus = TopLevel.GetTopLevel(this)?.FocusManager;
        var returnFocus = ResultGroupFlyoutContent.IsKeyboardFocusWithin;
        ResultGroupKeysButton.Flyout?.Hide();
        if (ReferenceEquals(history, owner.ResultHistory) &&
            TryChangeGroupDisclosure(owner, source, ReferenceEquals(button, ResultExpandAllGroups)) && returnFocus &&
            (focus?.GetFocusedElement() is null or TopLevel || ResultGroupFlyoutContent.IsKeyboardFocusWithin))
        {
            ResultGroupKeysButton.Focus(NavigationMethod.Tab);
        }
    }

    private static bool CanChangeGroupDisclosure(ResultTreeNodeViewModel node, bool expand) =>
        node.IsGroup && (node.IsGroupExpanded != expand || node.Children.Any(child => CanChangeGroupDisclosure(child, expand)));

    private bool TryChangeGroupDisclosure(RunspaceTabViewModel owner, HierarchicalTreeDataGridSource<ResultTreeNodeViewModel> source,
        bool expand, HierarchicalRow<ResultTreeNodeViewModel>? branch = null)
    {
        if (!IsCurrentResultActionGrid(ResultsTreeGrid, owner) || !ReferenceEquals(source, ResultsTreeGrid.Source) ||
            (branch is not null && (source.Rows.ModelIndexToRowIndex(branch.ModelIndexPath) is not (>= 0 and var index) || index >= source.Rows.Count ||
                !ReferenceEquals(source.Rows[index], branch))))
        {
            return false;
        }

        IEnumerable<ResultTreeNodeViewModel> roots = branch is null ? source.Items : [branch.Model];
        if (!roots.Any(node => CanChangeGroupDisclosure(node, expand)))
        {
            return false;
        }

        if (!expand)
        {
            // Prune the selection once, rather than scanning the remaining rows after each collapse.
            var selection = source.RowSelection!;
            var selected = selection.SelectedIndex;
            if (branch is null)
                GroupedResultSelection.RemoveHidden(selection, path => path.Count > 1, selected.Count > 1 ? selected.Slice(0, 1) : selected);
            else
                GroupedResultSelection.RemoveHidden(selection, path => branch.ModelIndexPath.IsAncestorOf(path), branch.ModelIndexPath);

            // TreeDataGrid does not visit below folded rows; reset their cached disclosure too.
            foreach (var root in roots)
            {
                ForgetExpansion(root);
            }
        }

        if (branch is null)
        {
            source.ExpandCollapseRecursive(node => expand && node.IsGroup);
        }
        else
        {
            source.ExpandCollapseRecursive(branch, node => expand && node.IsGroup);
        }
        return true;

        static void ForgetExpansion(ResultTreeNodeViewModel node)
        {
            if (!node.IsGroup)
            {
                return;
            }
            node.IsGroupExpanded = false;
            foreach (var child in node.Children)
            {
                ForgetExpansion(child);
            }
        }
    }

    private void FocusSelectedResultGroupKey()
    {
        var version = ++_resultGroupFocusVersion;
        var owner = CurrentResultGroupOwner;
        var focus = TopLevel.GetTopLevel(ResultGroupFlyoutContent)?.FocusManager;
        var origin = focus?.GetFocusedElement();
        Dispatcher.UIThread.Post(() =>
        {
            if (owner is null || !ReferenceEquals(owner, CurrentResultGroupOwner) ||
                version != _resultGroupFocusVersion || ResultGroupKeysButton.Flyout?.IsOpen != true ||
                (focus?.GetFocusedElement() is { } current && !ReferenceEquals(current, origin) && current is not TopLevel))
            {
                return;
            }

            if (ResultGroupKeyList.SelectedIndex is >= 0 and var index)
            {
                ResultGroupKeyList.ScrollIntoView(index);
                (ResultGroupKeyList.ContainerFromIndex(index) ?? ResultGroupKeyList).Focus(NavigationMethod.Tab);
            }
            else
            {
                ResultThenGroupByComboBox.Focus(NavigationMethod.Tab);
            }
        }, DispatcherPriority.Loaded);
    }

    private void OnResultGroupAddClick(object? sender, RoutedEventArgs e)
    {
        if (CurrentResultGroupOwner is { } owner && ResultGroupKeyAdd.IsEnabled &&
            ResultThenGroupByComboBox.SelectedItem is string key && owner.ResultGroupingOptions.Contains(key))
        {
            owner.SetResultGroupingKeys([.. owner.AuthoredResultGroupKeys, key]);
            RefreshResultGroupFlyout(key, resetDraft: true);
            if (ResultThenGroupByComboBox.IsEnabled)
            {
                ResultThenGroupByComboBox.Focus();
            }
            else
            {
                FocusSelectedResultGroupKey();
            }
        }
    }

    private void OnResultGroupMoveClick(object? sender, RoutedEventArgs e) =>
        ChangeResultGroup((keys, index) =>
        {
            var destination = index + (ReferenceEquals(sender, ResultGroupKeyUp) ? -1 : 1);
            if (destination < 0 || destination >= keys.Count)
            {
                return null;
            }
            (keys[destination], keys[index]) = (keys[index], keys[destination]);
            return keys[destination];
        });

    private void OnResultGroupRemoveClick(object? sender, RoutedEventArgs e) =>
        ChangeResultGroup((keys, index) =>
        {
            keys.RemoveAt(index);
            return keys.Count == 0 ? null : keys[Math.Min(index, keys.Count - 1)];
        });

    private void OnResultGroupClearClick(object? sender, RoutedEventArgs e) =>
        ChangeResultGroup((keys, _) =>
        {
            keys.RemoveRange(1, keys.Count - 1);
            return keys[0];
        });

    private void ChangeResultGroup(Func<List<string>, int, string?> change)
    {
        if (CurrentResultGroupOwner is { } owner && ResultGroupKeyList.SelectedIndex is >= 0 and var index &&
            index < owner.AuthoredResultGroupKeys.Count)
        {
            var keys = owner.AuthoredResultGroupKeys.ToList();
            var select = change(keys, index);
            owner.SetResultGroupingKeys(keys);
            RefreshResultGroupFlyout(select);
            FocusSelectedResultGroupKey();
        }
    }
}
