using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class RunspaceWorkspaceView
{
    private ResultColumnChooserCapture? _resultColumnChooser;
    private long _resultColumnJumpRevision;

    private void ConfigureResultColumnChooser()
    {
        // Keep native keyboard input in the same top level as the Results grid.
        if (ResultColumnChooserButton.Flyout is PopupFlyoutBase flyout)
            flyout.Popup.ShouldUseOverlayLayer = true;
        ResultColumnChooser.AddHandler(KeyDownEvent, OnResultColumnChooserKeyDown, RoutingStrategies.Tunnel);
        ResultColumnChooserList.SelectionChanged += (_, _) => UpdateResultColumnJumpState();
        DetachedFromVisualTree += (_, _) => CloseResultColumnChooser();
    }

    private void OnResultColumnsOpening(object? sender, EventArgs e)
    {
        ++_resultColumnJumpRevision;
        if (_viewModel is not { } owner || _trackedRunspace is not { IsBusy: false, GroupedResultsTreeSource: { } source } runspace ||
            !IsActiveResultGrid(ResultsTreeGrid, runspace) || !ReferenceEquals(ResultsTreeGrid.Source, source) ||
            runspace.VisibleResultColumns.Count == 0 || runspace.VisibleResultRows.Count == 0)
        {
            if (e is CancelEventArgs cancel)
            {
                cancel.Cancel = true;
            }
            return;
        }

        var shown = runspace.GetDisplayedGroupedResultColumns().ToHashSet(StringComparer.Ordinal);
        var choices = runspace.VisibleResultColumns.Select(key => new ResultColumnChoice(key, shown.Contains(key))).ToArray();
        var origin = ResultsTreeGrid.IsKeyboardFocusWithin
            ? TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() as Control : null;
        var columnIndex = ResultsTreeGrid.TryGetCell(origin, out var cell) ? cell.ColumnIndex
            : (origin as TreeDataGridColumnHeader ?? origin?.FindAncestorOfType<TreeDataGridColumnHeader>())?.ColumnIndex ?? -1;
        var selection = ResultsTreeGrid.RowSelection;
        _resultColumnChooser = new(owner, runspace, runspace.ResultHistory, source, shown, choices,
            origin, columnIndex, selection?.SelectedIndex ?? default, selection?.SelectedItem);
        ResultColumnChooserFilter.Text = string.Empty;
        FilterResultColumnChoices();
        if (columnIndex >= 0 && columnIndex < source.Columns.Count && source.Columns[columnIndex].Tag is string current &&
            choices.FirstOrDefault(choice => choice.Key == current) is { } active)
            ResultColumnChooserList.SelectedItem = active;
        UpdateResultColumnChoiceState();
    }

    private void OnResultColumnsOpened(object? sender, EventArgs e)
    {
        if (ResultColumnChooserList.SelectedItem is { } active) ResultColumnChooserList.ScrollIntoView(active);
        ResultColumnChooserFilter.Focus(NavigationMethod.Tab);
    }

    private void OnResultColumnsClosed(object? sender, EventArgs e)
    {
        _resultColumnChooser = null;
        ResultColumnChooserList.ItemsSource = null;
    }

    private void CloseResultColumnChooser(bool retireJump = true)
    {
        if (retireJump) ++_resultColumnJumpRevision;
        _resultColumnChooser = null;
        ResultColumnChooserButton.Flyout?.Hide();
    }

    private bool IsCurrentColumnChooser(ResultColumnChooserCapture capture) =>
        ReferenceEquals(_viewModel, capture.Owner) && ReferenceEquals(capture.Runspace, _trackedRunspace) &&
        ReferenceEquals(capture.Runspace.ResultHistory, capture.History) &&
        ReferenceEquals(capture.Runspace.GroupedResultsTreeSource, capture.Source) &&
        ReferenceEquals(ResultsTreeGrid.Source, capture.Source) && !capture.Runspace.IsBusy &&
        capture.Runspace.VisibleResultColumns.SequenceEqual(capture.Choices.Select(choice => choice.Key)) &&
        IsActiveResultGrid(ResultsTreeGrid, capture.Runspace);

    private void OnResultColumnsFilterChanged(object? sender, TextChangedEventArgs e) => FilterResultColumnChoices();

    private void FilterResultColumnChoices()
    {
        if (_resultColumnChooser is not { } capture)
        {
            return;
        }

        var selected = ResultColumnChooserList.SelectedItem;
        var query = ResultColumnChooserFilter.Text?.Trim() ?? string.Empty;
        var rows = capture.Choices.Where(choice => choice.Label.Contains(query, StringComparison.OrdinalIgnoreCase)).ToArray();
        ResultColumnChooserList.ItemsSource = rows;
        ResultColumnChooserList.SelectedItem = rows.Contains(selected) ? selected : rows.FirstOrDefault();
        ResultColumnChooserList.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault()?.ScrollToHome();
        ResultColumnChooserEmpty.IsVisible = rows.Length == 0;
        UpdateResultColumnJumpState();
    }

    private void UpdateResultColumnChoiceState()
    {
        if (_resultColumnChooser is not { } capture)
        {
            return;
        }

        var count = capture.Choices.Count(choice => choice.Shown);
        foreach (var choice in capture.Choices)
        {
            choice.CanToggle = !choice.Shown || count > 1;
        }
        ResultColumnChooserCount.Text = $"{count} of {capture.Choices.Length} shown";
        ResultColumnChooserApply.IsEnabled = capture.Choices.Any(choice => choice.Shown != capture.OriginallyShown.Contains(choice.Key));
        ResultColumnChooserShowAll.IsEnabled = count < capture.Choices.Length;
        UpdateResultColumnJumpState();
    }

    private void UpdateResultColumnJumpState() =>
        ResultColumnChooserJump.IsEnabled = _resultColumnChooser is { } capture && !ResultColumnChooserApply.IsEnabled &&
            ResultColumnChooserList.SelectedItem is ResultColumnChoice { Shown: true } choice &&
            capture.OriginallyShown.Contains(choice.Key);

    internal bool TryOpenResultsColumnJump()
    {
        if (_trackedRunspace is not { IsBusy: false, GroupedResultsTreeSource: { } source } runspace ||
            !ResultsTreeGrid.IsKeyboardFocusWithin || !IsActiveResultGrid(ResultsTreeGrid, runspace) ||
            !ReferenceEquals(ResultsTreeGrid.Source, source) || runspace.VisibleResultRows.Count == 0 ||
            !ResultColumnChooserButton.IsEffectivelyVisible || ResultColumnChooserButton.Flyout is not { } flyout ||
            ResultsTreeGrid.TryGetCell(TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() as Control, out var focused) &&
            focused.IsEditing)
            return false;

        flyout.ShowAt(ResultColumnChooserButton);
        return flyout.IsOpen;
    }

    private void OnResultColumnChooserJump(object? sender, RoutedEventArgs e) => JumpToResultColumn();

    private void JumpToResultColumn()
    {
        if (_resultColumnChooser is not { } capture || !IsCurrentColumnChooser(capture) || !ResultColumnChooserJump.IsEnabled ||
            ResultColumnChooserList.SelectedItem is not ResultColumnChoice { Shown: true } choice ||
            ResultsTreeGrid is not { Columns: { } columns, RowSelection: { } selection, Rows: { } rows } grid ||
            TopLevel.GetTopLevel(this)?.FocusManager is not { } focus || !SameRow())
            return;

        var index = Enumerable.Range(0, columns.Count).FirstOrDefault(i => Equals(columns[i].Tag, choice.Key), -1);
        if (index < 0) return;
        var column = columns[index];
        var revision = ++_resultColumnJumpRevision;
        CloseResultColumnChooser(retireJump: false);
        var closedFocus = focus.GetFocusedElement();

        Dispatcher.UIThread.Post(() =>
        {
            if (!OwnsJump()) return;
            if (capture.SelectedModel is ResultTreeNodeViewModel { Row: not null } &&
                rows.ModelIndexToRowIndex(capture.SelectedPath) is >= 0 and var rowIndex)
                grid.RowsPresenter?.BringIntoView(rowIndex);
            if (!OwnsJump()) return;
            RevealResultColumn(grid, index);

            Dispatcher.UIThread.Post(() =>
            {
                if (!OwnsJump()) return;
                Control? target = null;
                if (capture.SelectedModel is ResultTreeNodeViewModel { Row: not null } &&
                    rows.ModelIndexToRowIndex(capture.SelectedPath) is >= 0 and var current &&
                    grid.TryGetRow(current) is { } row && ReferenceEquals(row.Model, capture.SelectedModel))
                    target = row.TryGetCell(index);
                target ??= grid.ColumnHeadersPresenter?.TryGetElement(index);

                if (target?.Focus(NavigationMethod.Tab) == true)
                {
                    if (ReferenceEquals(grid.Source, capture.Source) && SameRow())
                    {
                        RevealResultColumn(grid, index);
                        capture.Owner.StatusText = $"Showing column {choice.Label}.";
                    }
                }
            }, DispatcherPriority.Loaded);
        }, DispatcherPriority.Loaded);

        bool SameRow() => ReferenceEquals(grid.RowSelection, selection) && selection.SelectedIndex == capture.SelectedPath &&
            ReferenceEquals(selection.SelectedItem, capture.SelectedModel);

        bool OwnsJump() => revision == _resultColumnJumpRevision && _resultColumnChooser is null &&
            IsCurrentColumnChooser(capture) && ReferenceEquals(grid.Rows, rows) && ReferenceEquals(grid.Columns, columns) &&
            index < columns.Count && ReferenceEquals(columns[index], column) && SameRow() &&
            (focus.GetFocusedElement() is null or TopLevel || ReferenceEquals(focus.GetFocusedElement(), closedFocus) ||
             ReferenceEquals(focus.GetFocusedElement(), capture.Origin) || ReferenceEquals(focus.GetFocusedElement(), ResultColumnChooserButton));
    }

    private void OnResultColumnChoiceClick(object? sender, RoutedEventArgs e)
    {
        if (sender is CheckBox { DataContext: ResultColumnChoice choice })
        {
            ToggleColumnChoice(choice);
        }
    }

    private void ToggleColumnChoice(ResultColumnChoice choice)
    {
        if (_resultColumnChooser is { } capture && IsCurrentColumnChooser(capture) &&
            capture.Choices.Contains(choice) && choice.CanToggle)
        {
            choice.Shown = !choice.Shown;
            ResultColumnChooserList.SelectedItem = choice;
            UpdateResultColumnChoiceState();
        }
    }

    private void OnResultColumnChooserShowAll(object? sender, RoutedEventArgs e)
    {
        if (_resultColumnChooser is { } capture && IsCurrentColumnChooser(capture))
        {
            foreach (var choice in capture.Choices)
            {
                choice.Shown = true;
            }
            UpdateResultColumnChoiceState();
        }
    }

    private void OnResultColumnChooserApply(object? sender, RoutedEventArgs e) => ApplyResultColumnChoices();

    private void ApplyResultColumnChoices()
    {
        if (_resultColumnChooser is not { } capture || !IsCurrentColumnChooser(capture) || !ResultColumnChooserApply.IsEnabled)
        {
            return;
        }
        var shown = capture.Choices.Where(choice => choice.Shown).Select(choice => choice.Key).ToHashSet(StringComparer.Ordinal);
        CloseResultColumnChooser();
        if (IsCurrentColumnChooser(capture))
        {
            capture.Owner.ApplyGroupedResultColumnVisibility(capture.Runspace, shown);
            if (ReferenceEquals(_trackedRunspace, capture.Runspace))
            {
                ResultColumnChooserButton.Focus(NavigationMethod.Tab);
            }
        }
    }

    private void OnResultColumnChooserCancel(object? sender, RoutedEventArgs e)
    {
        var capture = _resultColumnChooser;
        CloseResultColumnChooser();
        if (capture is not null && IsCurrentColumnChooser(capture))
        {
            if (!TryRestoreColumnChooserFocus(capture))
                ResultColumnChooserButton.Focus(NavigationMethod.Tab);
        }
    }

    private bool TryRestoreColumnChooserFocus(ResultColumnChooserCapture capture)
    {
        if (capture.Origin is not { IsEffectivelyVisible: true } origin || capture.OriginColumnIndex < 0) return false;
        if (ResultsTreeGrid.TryGetCell(origin, out var cell))
        {
            if (cell.ColumnIndex != capture.OriginColumnIndex ||
                ResultsTreeGrid.TryGetRow(cell.RowIndex) is not { } row || !ReferenceEquals(row.Model, capture.SelectedModel))
                return false;
        }
        else if ((origin as TreeDataGridColumnHeader ?? origin.FindAncestorOfType<TreeDataGridColumnHeader>())?.ColumnIndex != capture.OriginColumnIndex)
            return false;
        return origin.Focus(NavigationMethod.Tab);
    }

    private void OnResultColumnChooserKeyDown(object? sender, KeyEventArgs e)
    {
        if (e is { Key: Key.Escape, KeyModifiers: KeyModifiers.None })
        {
            e.Handled = true;
            OnResultColumnChooserCancel(sender, e);
        }
        else if (e is { Key: Key.Enter, KeyModifiers: KeyModifiers.Control or KeyModifiers.Meta })
        {
            e.Handled = true;
            ApplyResultColumnChoices();
        }
        else if (e is { Key: Key.Enter, KeyModifiers: KeyModifiers.None } &&
            (ResultColumnChooserFilter.IsKeyboardFocusWithin || ResultColumnChooserList.IsKeyboardFocusWithin))
        {
            e.Handled = true;
            JumpToResultColumn();
        }
        else if (e is { Key: Key.Down, KeyModifiers: KeyModifiers.None } && ResultColumnChooserFilter.IsKeyboardFocusWithin &&
            ResultColumnChooserList.SelectedItem is { } selected)
        {
            ResultColumnChooserList.ScrollIntoView(selected);
            if (ResultColumnChooserList.ContainerFromItem(selected) is ListBoxItem row)
            {
                row.Focus(NavigationMethod.Directional);
            }
            else
            {
                ResultColumnChooserList.Focus(NavigationMethod.Directional);
            }
            e.Handled = true;
        }
        else if (e is { Key: Key.Space, KeyModifiers: KeyModifiers.None } && ResultColumnChooserList.IsKeyboardFocusWithin &&
            ResultColumnChooserList.SelectedItem is ResultColumnChoice choice)
        {
            e.Handled = true;
            ToggleColumnChoice(choice);
        }
    }

    private sealed record ResultColumnChooserCapture(MainWindowViewModel Owner, RunspaceTabViewModel Runspace,
        CancellationTokenSource History, ITreeDataGridSource Source, HashSet<string> OriginallyShown, ResultColumnChoice[] Choices,
        Control? Origin, int OriginColumnIndex, IndexPath SelectedPath, object? SelectedModel);
}
