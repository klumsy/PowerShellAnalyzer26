using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.Views;

public partial class RunspaceWorkspaceView
{
    private ResultFilterCapture? _resultFilter;
    private CancellationTokenSource? _resultFilterRequest;
    private CancellationTokenSource? _resultCellFilterRequest;
    private ResultColumnFiltersWindow? _resultColumnFiltersWindow;

    private void ConfigureResultFilter()
    {
        ResultFilterContent.AddHandler(KeyDownEvent, OnResultFilterKeyDown, RoutingStrategies.Tunnel);
        DetachedFromVisualTree += (_, _) => CloseResultFilter();
    }

    private void OnResultFilterOpening(object? sender, EventArgs e)
    {
        if (_viewModel is not { } owner || _trackedRunspace is not { } runspace ||
            !owner.CanEditGroupedResultFilter(runspace) || !ReferenceEquals(ResultsTreeGrid.Source, runspace.GroupedResultsTreeSource) ||
            !IsActiveResultGrid(ResultsTreeGrid, runspace))
        {
            if (e is CancelEventArgs cancel)
            {
                cancel.Cancel = true;
            }
            return;
        }

        var filter = runspace.GroupedFilter;
        var columns = runspace.CachedResultProjection?.Columns;
        var missing = columns is null ? [] : filter?.Columns.Where(rule => !columns.Contains(rule.Column, StringComparer.Ordinal))
            .Select(rule => ResultTableColumn.Label(rule.Column, compact: true)).ToArray() ?? [];
        _resultFilter = new(owner, runspace, runspace.ResultHistory, runspace.GroupedResultsTreeSource, filter?.Query ?? "",
            filter?.Columns.Count ?? 0, runspace.KeepGroupedResultFilter, missing);
        ResultFilterInput.Text = _resultFilter.Query;
        ResultFilterKeep.IsChecked = _resultFilter.Keep;
        ShowResultFilterPrompt();
    }

    private void OnResultFilterOpened(object? sender, EventArgs e)
    {
        ResultFilterInput.Focus(NavigationMethod.Tab);
        ResultFilterInput.SelectAll();
    }

    private void OnResultFilterClosed(object? sender, EventArgs e)
    {
        _resultFilter = null;
        _resultFilterRequest?.Cancel();
        _resultFilterRequest = null;
    }

    private void CloseResultFilter()
    {
        OnResultFilterClosed(null, EventArgs.Empty);
        CancelResultCellFilter();
        ResultFilterButton.Flyout?.Hide();
        _resultColumnFiltersWindow?.Close();
    }

    private bool IsCurrentResultFilter(ResultFilterCapture capture) => ReferenceEquals(_resultFilter, capture) &&
        ReferenceEquals(_viewModel, capture.Owner) && ReferenceEquals(_trackedRunspace, capture.Runspace) &&
        ReferenceEquals(capture.Runspace.ResultHistory, capture.History) &&
        ReferenceEquals(capture.Runspace.GroupedResultsTreeSource, capture.Source) &&
        ReferenceEquals(ResultsTreeGrid.Source, capture.Source) &&
        capture.Owner.CanEditGroupedResultFilter(capture.Runspace) && IsActiveResultGrid(ResultsTreeGrid, capture.Runspace);

    private void OnResultFilterTextChanged(object? sender, TextChangedEventArgs e) => ShowResultFilterPrompt();
    private void OnResultFilterKeepChanged(object? sender, RoutedEventArgs e) => ShowResultFilterPrompt();

    private void ShowResultFilterPrompt()
    {
        var pending = _resultFilterRequest is not null;
        var query = ResultFilterInput.Text?.Trim() ?? "";
        var keep = ResultFilterKeep.IsChecked == true;
        ResultFilterInput.IsReadOnly = pending;
        ResultFilterKeep.IsEnabled = !pending && _resultFilter is { } options && (query.Length != 0 || options.ColumnCount != 0);
        ResultFilterApply.IsEnabled = !pending && _resultFilter is { } capture && (query != capture.Query || keep != capture.Keep);
        ResultFilterClear.IsEnabled = !pending && _resultFilter is { } filter && (filter.Query.Length > 0 || filter.ColumnCount > 0);
        ResultColumnFiltersButton.IsEnabled = !pending && _resultFilter is { } current &&
            query == current.Query && keep == current.Keep && current.Owner.CanFilterGroupedResults(current.Runspace);
        ResultColumnFiltersButton.Content = _resultFilter is { ColumnCount: > 0 } active
            ? $"Column filters ({active.ColumnCount})..." : "Column filters...";
        ResultFilterStatus.Text = pending ? "Matching captured rows..." : _resultFilter is { MissingColumns.Length: > 0 } filtered
            ? $"Columns not captured: {string.Join(", ", filtered.MissingColumns.Take(3))}{(filtered.MissingColumns.Length > 3 ? ", ..." : "")}. The rules still apply."
            : _resultFilter is { Runspace.ResultRows.Count: 0 } ? "No rows in this run. You can still edit or clear the filter."
            : "Every word must match a captured cell, even in hidden columns.";
    }

    private async Task ApplyResultFilterAsync(string query, bool clearColumns = false)
    {
        if (_resultFilterRequest is not null || _resultFilter is not { } capture || !IsCurrentResultFilter(capture))
        {
            return;
        }
        using var request = new CancellationTokenSource();
        _resultFilterRequest = request;
        ShowResultFilterPrompt();
        try
        {
            var applied = await capture.Owner.SetGroupedResultFilterAsync(capture.Runspace, query,
                () => ReferenceEquals(_resultFilterRequest, request) && IsCurrentResultFilter(capture), request.Token, clearColumns,
                keep: ResultFilterKeep.IsChecked == true);
            if (applied && ReferenceEquals(_resultFilter, capture))
            {
                CloseResultFilter();
            }
        }
        finally
        {
            if (ReferenceEquals(_resultFilterRequest, request))
            {
                _resultFilterRequest = null;
                ShowResultFilterPrompt();
            }
        }
    }

    private async void OnResultFilterKeyDown(object? sender, KeyEventArgs e)
    {
        if (e is { Key: Key.Escape, KeyModifiers: KeyModifiers.None })
        {
            e.Handled = true;
            CloseResultFilter();
        }
        else if (e is { Key: Key.Enter, KeyModifiers: KeyModifiers.None } && ResultFilterInput.IsFocused)
        {
            e.Handled = true;
            if (ResultFilterApply.IsEnabled)
            {
                await ApplyResultFilterAsync(ResultFilterInput.Text ?? "");
            }
        }
    }

    private async void OnResultFilterApplyClick(object? sender, RoutedEventArgs e) =>
        await ApplyResultFilterAsync(ResultFilterInput.Text ?? "");
    private async void OnResultFilterClearClick(object? sender, RoutedEventArgs e) => await ApplyResultFilterAsync("", clearColumns: true);
    private void OnResultFilterCancelClick(object? sender, RoutedEventArgs e) => CloseResultFilter();

    private async void OnResultColumnFiltersClick(object? sender, RoutedEventArgs e)
    {
        if (_resultFilter is not { } capture || !IsCurrentResultFilter(capture) || _resultColumnFiltersWindow is not null ||
            !capture.Owner.CanFilterGroupedResults(capture.Runspace) || capture.Runspace.CachedResultProjection is not { } table ||
            TopLevel.GetTopLevel(this) is not Window parent) return;
        var original = capture.Runspace.GroupedFilter;
        var model = new ResultColumnFiltersViewModel(table.Columns, original?.Columns ?? []);
        if (model.Columns.Count == 0) return;
        // The popup must close before the modal takes focus.
        ResultFilterButton.Flyout?.Hide();
        var window = _resultColumnFiltersWindow = new(model, table, capture.History.Token, IsCurrent,
            (rules, token) => capture.Owner.SetGroupedResultFilterAsync(capture.Runspace, capture.Query, rules, IsCurrent, token));
        try { await window.ShowDialog(parent); }
        finally
        {
            if (ReferenceEquals(_resultColumnFiltersWindow, window)) _resultColumnFiltersWindow = null;
            if (ReferenceEquals(_trackedRunspace, capture.Runspace) && ResultFilterButton.IsEffectivelyVisible)
                ResultFilterButton.Focus(NavigationMethod.Tab);
        }

        bool IsCurrent() => ReferenceEquals(_viewModel, capture.Owner) && ReferenceEquals(_trackedRunspace, capture.Runspace) &&
            capture.Owner.CanFilterGroupedResults(capture.Runspace) && ReferenceEquals(capture.Runspace.ResultHistory, capture.History) &&
            ReferenceEquals(capture.Runspace.CachedResultProjection, table) && ReferenceEquals(capture.Runspace.GroupedFilter, original) &&
            ReferenceEquals(ResultsTreeGrid.Source, capture.Source) && IsActiveResultGrid(ResultsTreeGrid, capture.Runspace);
    }

    private sealed record ResultFilterCapture(MainWindowViewModel Owner, RunspaceTabViewModel Runspace,
        CancellationTokenSource History, object? Source, string Query, int ColumnCount, bool Keep, string[] MissingColumns);
}
