using System.Collections.Specialized;
using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class BreakpointsWindow
{
    private readonly HashSet<BreakpointViewModel> _observedBreakpoints = [];
    private MainWindowViewModel? _filterViewModel;
    private RunspaceTabViewModel? _filterRunspace;
    private string[] _filterTerms = [];
    private bool _filterRefreshQueued;
    private bool _filterClosed;

    private void ConfigureBreakpointFilter()
    {
        DataContextChanged += (_, _) => TrackFilterViewModel(DataContext as MainWindowViewModel);
        Closed += (_, _) =>
        {
            _filterClosed = true;
            TrackFilterViewModel(null);
        };
        BreakpointFilterInput.TextChanged += (_, _) => RefreshBreakpointFilter();
        AddHandler(KeyDownEvent, OnBreakpointFilterKeyDown, RoutingStrategies.Tunnel);
        TrackFilterViewModel(DataContext as MainWindowViewModel);
    }

    private void TrackFilterViewModel(MainWindowViewModel? viewModel)
    {
        if (_filterViewModel is not null)
        {
            _filterViewModel.PropertyChanged -= OnFilterViewModelChanged;
        }

        _filterViewModel = viewModel;
        if (viewModel is not null)
        {
            viewModel.PropertyChanged += OnFilterViewModelChanged;
        }
        TrackFilterRunspace(viewModel?.SelectedRunspace);
    }

    private void OnFilterViewModelChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(MainWindowViewModel.SelectedRunspace))
        {
            TrackFilterRunspace(_filterViewModel?.SelectedRunspace);
        }
    }

    private void TrackFilterRunspace(RunspaceTabViewModel? runspace)
    {
        if (!ReferenceEquals(_filterRunspace, runspace))
        {
            if (_filterRunspace is not null)
            {
                _filterRunspace.Breakpoints.CollectionChanged -= OnFilterBreakpointsChanged;
            }

            _filterRunspace = runspace;
            if (runspace is not null)
            {
                runspace.Breakpoints.CollectionChanged += OnFilterBreakpointsChanged;
            }
            SyncObservedBreakpoints();
            BreakpointGrid.SelectedItem = null;
        }

        RefreshBreakpointFilter();
    }

    private void OnFilterBreakpointsChanged(object? sender, NotifyCollectionChangedEventArgs args) =>
        QueueBreakpointFilterRefresh();

    private void SyncObservedBreakpoints()
    {
        var rows = _filterRunspace?.Breakpoints.ToHashSet() ?? [];
        foreach (var removed in _observedBreakpoints.Except(rows).ToArray())
        {
            removed.PropertyChanged -= OnFilterBreakpointChanged;
            _observedBreakpoints.Remove(removed);
        }

        foreach (var row in rows)
        {
            if (_observedBreakpoints.Add(row))
            {
                row.PropertyChanged += OnFilterBreakpointChanged;
            }
        }
    }

    private void OnFilterBreakpointChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (_filterTerms.Length != 0 && args.PropertyName is nameof(BreakpointViewModel.Trigger) or
            nameof(BreakpointViewModel.KindLabel) or nameof(BreakpointViewModel.State) or
            nameof(BreakpointViewModel.ScopeLabel) or nameof(BreakpointViewModel.Path) or nameof(BreakpointViewModel.ActionLabel))
        {
            QueueBreakpointFilterRefresh();
        }
    }

    private void QueueBreakpointFilterRefresh()
    {
        if (_filterRefreshQueued)
        {
            return;
        }

        // A native refresh can change several properties and move rows in the same dispatcher turn.
        _filterRefreshQueued = true;
        Dispatcher.UIThread.Post(() =>
        {
            _filterRefreshQueued = false;
            if (!_filterClosed)
            {
                SyncObservedBreakpoints();
                RefreshBreakpointFilter();
            }
        });
    }

    private void RefreshBreakpointFilter()
    {
        var text = BreakpointFilterInput.Text ?? string.Empty;
        _filterTerms = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var rows = _filterRunspace?.Breakpoints;
        var total = rows?.Count ?? 0;
        var isFiltered = _filterTerms.Length != 0;
        var matches = isFiltered ? rows?.Where(MatchesBreakpoint).ToArray() ?? [] : null;
        IEnumerable<BreakpointViewModel>? visible = isFiltered ? matches : rows;
        var shown = matches?.Length ?? total;

        if (!ReferenceEquals(BreakpointGrid.ItemsSource, visible) &&
            (!isFiltered || BreakpointGrid.ItemsSource is not BreakpointViewModel[] previous || !previous.SequenceEqual(matches!)))
        {
            var selected = BreakpointGrid.SelectedItem as BreakpointViewModel;
            BreakpointGrid.ItemsSource = visible;
            BreakpointGrid.SelectedItem = selected is not null && visible?.Contains(selected) == true ? selected : null;
        }

        ClearBreakpointFilterButton.IsEnabled = text.Length != 0;
        BreakpointFilterCount.Text = isFiltered ? $"{shown} of {total} shown"
            : total == 1 ? "1 breakpoint" : $"{total} breakpoints";
        BreakpointFilterEmptyState.Text = total == 0 ? "No breakpoints in this runspace." : "No breakpoints match this filter.";
        BreakpointFilterEmptyState.IsVisible = shown == 0;
    }

    private bool MatchesBreakpoint(BreakpointViewModel row) => _filterTerms.All(term =>
        Contains(row.Trigger, term) || Contains(row.KindLabel, term) || Contains(row.State, term) ||
        Contains(row.ScopeLabel, term) || Contains(row.Path, term) || Contains(row.ActionLabel, term));

    private static bool Contains(string field, string term) => field.Contains(term, StringComparison.OrdinalIgnoreCase);

    private bool IsVisibleBreakpoint(BreakpointViewModel row) =>
        BreakpointGrid.ItemsSource is IEnumerable<BreakpointViewModel> visible && visible.Contains(row);

    private void OnClearBreakpointFilterClick(object? sender, RoutedEventArgs args)
    {
        BreakpointFilterInput.Clear();
        BreakpointFilterInput.Focus(NavigationMethod.Tab);
    }

    private void OnBreakpointFilterKeyDown(object? sender, KeyEventArgs args)
    {
        if (args.Key == Key.F && args.KeyModifiers is KeyModifiers.Control or KeyModifiers.Meta)
        {
            args.Handled = BreakpointFilterInput.Focus(NavigationMethod.Tab);
            BreakpointFilterInput.SelectAll();
        }
        else if (BreakpointFilterInput.IsFocused && args.KeyModifiers == KeyModifiers.None)
        {
            if (args.Key == Key.Escape && !string.IsNullOrEmpty(BreakpointFilterInput.Text))
            {
                args.Handled = true;
                BreakpointFilterInput.Clear();
            }
            else if (args.Key == Key.Down &&
                BreakpointGrid.ItemsSource is IEnumerable<BreakpointViewModel> rows && rows.FirstOrDefault() is { } first)
            {
                var selected = BreakpointGrid.SelectedItem as BreakpointViewModel ?? first;
                BreakpointGrid.SelectedItem = selected;
                BreakpointGrid.ScrollIntoView(selected, column: null);
                args.Handled = BreakpointGrid.Focus(NavigationMethod.Tab);
            }
        }
    }
}
