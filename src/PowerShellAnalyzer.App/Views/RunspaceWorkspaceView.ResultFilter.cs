using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class RunspaceWorkspaceView
{
    private ResultFilterCapture? _resultFilter;
    private CancellationTokenSource? _resultFilterRequest;

    private void ConfigureResultFilter()
    {
        ResultFilterContent.AddHandler(KeyDownEvent, OnResultFilterKeyDown, RoutingStrategies.Tunnel);
        DetachedFromVisualTree += (_, _) => CloseResultFilter();
    }

    private void OnResultFilterOpening(object? sender, EventArgs e)
    {
        if (_viewModel is not { } owner || _trackedRunspace is not { GroupedResultsTreeSource: { } source } runspace ||
            !owner.CanFilterGroupedResults(runspace) || !ReferenceEquals(ResultsTreeGrid.Source, source) ||
            !IsActiveResultGrid(ResultsTreeGrid, runspace))
        {
            if (e is CancelEventArgs cancel)
            {
                cancel.Cancel = true;
            }
            return;
        }

        _resultFilter = new(owner, runspace, runspace.ResultHistory, source, runspace.GroupedFilter?.Query ?? "");
        ResultFilterInput.Text = _resultFilter.Query;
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
        ResultFilterButton.Flyout?.Hide();
    }

    private bool IsCurrentResultFilter(ResultFilterCapture capture) => ReferenceEquals(_resultFilter, capture) &&
        ReferenceEquals(_viewModel, capture.Owner) && ReferenceEquals(_trackedRunspace, capture.Runspace) &&
        ReferenceEquals(capture.Runspace.ResultHistory, capture.History) &&
        ReferenceEquals(capture.Runspace.GroupedResultsTreeSource, capture.Source) &&
        ReferenceEquals(ResultsTreeGrid.Source, capture.Source) &&
        capture.Owner.CanFilterGroupedResults(capture.Runspace) && IsActiveResultGrid(ResultsTreeGrid, capture.Runspace);

    private void OnResultFilterTextChanged(object? sender, TextChangedEventArgs e) => ShowResultFilterPrompt();

    private void ShowResultFilterPrompt()
    {
        var pending = _resultFilterRequest is not null;
        ResultFilterInput.IsReadOnly = pending;
        ResultFilterApply.IsEnabled = !pending && _resultFilter is { } capture &&
            (ResultFilterInput.Text?.Trim() ?? "") != capture.Query;
        ResultFilterClear.IsEnabled = !pending && _resultFilter is { Query.Length: > 0 };
        ResultFilterStatus.Text = pending ? "Matching captured rows..." : "Every word must match a captured cell, even in hidden columns.";
    }

    private async Task ApplyResultFilterAsync(string query)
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
                () => ReferenceEquals(_resultFilterRequest, request) && IsCurrentResultFilter(capture), request.Token);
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
    private async void OnResultFilterClearClick(object? sender, RoutedEventArgs e) => await ApplyResultFilterAsync("");
    private void OnResultFilterCancelClick(object? sender, RoutedEventArgs e) => CloseResultFilter();

    private sealed record ResultFilterCapture(MainWindowViewModel Owner, RunspaceTabViewModel Runspace,
        CancellationTokenSource History, object Source, string Query);
}
