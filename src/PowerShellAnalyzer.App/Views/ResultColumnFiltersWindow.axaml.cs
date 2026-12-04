using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.Views;

public partial class ResultColumnFiltersWindow : Window
{
    public ResultColumnFiltersWindow()
    {
        InitializeComponent();
        AddHandler(KeyDownEvent, OnWindowKeyDown, RoutingStrategies.Tunnel);
    }

    private CancellationTokenSource? _lifetime;
    private CancellationTokenSource? _load;
    private bool _syncingMode;
    private Func<IReadOnlyList<ResultColumnPredicate>, CancellationToken, Task<bool>>? _apply;
    private ResultColumnFiltersViewModel? Model => DataContext as ResultColumnFiltersViewModel;

    internal ResultColumnFiltersWindow(ResultColumnFiltersViewModel model, ResultTableProjection table,
        CancellationToken history, Func<bool> isCurrent,
        Func<IReadOnlyList<ResultColumnPredicate>, CancellationToken, Task<bool>> apply) : this()
    {
        var lifetime = _lifetime = CancellationTokenSource.CreateLinkedTokenSource(history);
        _apply = apply;
        DataContext = model;
        Opened += (_, _) =>
        {
            _ = LoadAsync();
            Dispatcher.UIThread.Post(() =>
            {
                if (!IsVisible) return;
                var selected = FacetColumns.SelectedItem;
                (selected is null ? FacetColumns : FacetColumns.ContainerFromItem(selected) ?? FacetColumns).Focus();
            }, DispatcherPriority.Loaded);
        };
        model.PropertyChanged += OnPropertyChanged;
        Closed += (_, _) =>
        {
            model.PropertyChanged -= OnPropertyChanged;
            lifetime.Cancel();
            lifetime.Dispose();
        };

        void OnPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(ResultColumnFiltersViewModel.SelectedColumn) && IsVisible)
                _ = LoadAsync();
        }

        async Task LoadAsync()
        {
            _load?.Cancel();
            var column = model.SelectedColumn;
            if (column is null || lifetime.IsCancellationRequested) return;
            if (!isCurrent())
            {
                model.Notice = "Results changed. Reopen column filters.";
                return;
            }

            if (column.IsMissing)
            {
                model.UpdateNotice();
                FacetValues.SelectedIndex = -1;
                return;
            }

            using var request = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            _load = request;
            model.Notice = "Counting captured values...";
            try
            {
                var facet = await Task.Run(() => ResultColumnFacet.Read(table, column.Key, request.Token), request.Token);
                if (!request.IsCancellationRequested && ReferenceEquals(_load, request) && isCurrent())
                {
                    // Replacing the modes can clear ComboBox selection. Restore the exact staged choice
                    // after installing the new list, without interpreting the reset as user input.
                    _syncingMode = true;
                    try
                    {
                        model.SetFacet(column, facet);
                        FacetMode.SelectedItem = model.SelectedMode;
                    }
                    finally { _syncingMode = false; }
                    FacetValues.SelectedIndex = facet.Values.Count > 0 ? 0 : -1;
                }
            }
            catch (OperationCanceledException) when (request.IsCancellationRequested) { }
            finally
            {
                if (ReferenceEquals(_load, request)) _load = null;
            }
        }
    }

    private void OnModeChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (!_syncingMode && ReferenceEquals(e.Source, FacetMode) && Model is { } model &&
            FacetMode.SelectedItem is ResultColumnFiltersViewModel.ModeChoice mode) model.SelectedMode = mode;
    }

    private async void OnApply(object? sender, RoutedEventArgs e)
    {
        if (Model is not { CanApply: true } model || _apply is not { } apply ||
            _lifetime is not { IsCancellationRequested: false } lifetime) return;
        var token = lifetime.Token;
        model.IsApplying = true;
        model.Notice = "Arranging matching rows...";
        try
        {
            var applied = await apply(model.Capture(), token);
            if (token.IsCancellationRequested) return;
            if (applied) Close();
            else model.Notice = "Results changed. Reopen column filters.";
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally { model.IsApplying = false; }
    }

    private void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers != KeyModifiers.None) return;
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Close();
        }
        else if (e.Key == Key.Enter && (FacetRangeLower.IsFocused || FacetRangeUpper.IsFocused))
        {
            e.Handled = true;
            OnApply(sender, e);
        }
        else if (e.Key == Key.Down && FacetSearch.IsFocused && Model is { CanSelectValues: true } && FacetValues.Items.Count > 0)
        {
            e.Handled = true;
            if (FacetValues.SelectedIndex < 0) FacetValues.SelectedIndex = 0;
            var selected = FacetValues.SelectedItem;
            FacetValues.ScrollIntoView(FacetValues.SelectedIndex);
            Dispatcher.UIThread.Post(() =>
            {
                if (IsVisible && FacetSearch.IsFocused && ReferenceEquals(FacetValues.SelectedItem, selected) && selected is not null)
                    FacetValues.ContainerFromItem(selected)?.Focus(NavigationMethod.Tab);
            }, DispatcherPriority.Loaded);
        }
        else if (e.Key == Key.Space && FacetValues.IsKeyboardFocusWithin &&
                 FacetValues.SelectedItem is ResultColumnFiltersViewModel.Choice choice && e.Source is not CheckBox)
        {
            e.Handled = true;
            Model?.Toggle(choice);
        }
    }

    private void OnResetColumn(object? sender, RoutedEventArgs e) => Model?.ResetColumn();
    private void OnSelectShown(object? sender, RoutedEventArgs e) => Model?.ToggleShown(select: true);
    private void OnClearShown(object? sender, RoutedEventArgs e) => Model?.ToggleShown(select: false);
    private void OnCancel(object? sender, RoutedEventArgs e) => Close();
}
