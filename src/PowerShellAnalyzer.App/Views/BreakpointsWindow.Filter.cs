using System.Collections.Specialized;
using System.ComponentModel;
using Avalonia.Collections;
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
    private IEnumerable<BreakpointViewModel>? _visibleBreakpoints;
    private bool _filterRefreshQueued;
    private bool _sortRefreshQueued;
    private bool _filterClosed;

    internal void FocusInitialFilter() => BreakpointFilterInput.Focus(NavigationMethod.Tab);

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
            BreakpointGrid.SelectedItems.Clear();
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
        var changedSortKey = BreakpointGrid.CollectionView?.SortDescriptions.Any(sort => sort.PropertyPath == args.PropertyName) == true;
        var changedFilterKey = _filterTerms.Length != 0 && args.PropertyName is nameof(BreakpointViewModel.Trigger) or
            nameof(BreakpointViewModel.KindLabel) or nameof(BreakpointViewModel.State) or
            nameof(BreakpointViewModel.ScopeLabel) or nameof(BreakpointViewModel.Path) or nameof(BreakpointViewModel.ActionLabel);
        if (changedSortKey || changedFilterKey || args.PropertyName == nameof(BreakpointViewModel.Enabled))
        {
            _sortRefreshQueued |= changedSortKey;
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
            var refreshSort = _sortRefreshQueued;
            _sortRefreshQueued = false;
            if (!_filterClosed)
            {
                SyncObservedBreakpoints();
                RefreshBreakpointFilter(refreshSort);
            }
        });
    }

    private void RefreshBreakpointFilter(bool refreshSort = false)
    {
        var text = BreakpointFilterInput.Text ?? string.Empty;
        _filterTerms = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var rows = _filterRunspace?.Breakpoints;
        var total = rows?.Count ?? 0;
        var isFiltered = _filterTerms.Length != 0;
        var matches = isFiltered ? rows?.Where(MatchesBreakpoint).ToArray() ?? [] : null;
        var sorts = BreakpointGrid.CollectionView?.SortDescriptions.ToArray() ?? [];
        IEnumerable<BreakpointViewModel>? visible = isFiltered ? matches : sorts.Length > 0 ? rows?.ToArray() : rows;
        var shown = matches?.Length ?? total;

        var rowsChanged = !ReferenceEquals(_visibleBreakpoints, visible) &&
            (_visibleBreakpoints is not BreakpointViewModel[] previous || visible is not BreakpointViewModel[] next ||
             !previous.SequenceEqual(next));
        if (rowsChanged || refreshSort && sorts.Length > 0)
        {
            BindBreakpointRows(visible, sorts);
        }

        ClearBreakpointFilterButton.IsEnabled = text.Length != 0;
        BreakpointFilterCount.Text = isFiltered ? $"{shown} of {total} shown"
            : total == 1 ? "1 breakpoint" : $"{total} breakpoints";
        BreakpointFilterEmptyState.Text = total == 0 ? "No breakpoints in this runspace." : "No breakpoints match this filter.";
        BreakpointFilterEmptyState.IsVisible = shown == 0;
        SelectShownBreakpointsButton.IsEnabled = shown > 1;
        RefreshBatchActions();
    }

    private void OnBreakpointSorting(object? sender, DataGridColumnEventArgs args)
    {
        args.Handled = true;
        if (args.Column.SortMemberPath is not { Length: > 0 } key || _visibleBreakpoints is not { } rows)
        {
            return;
        }

        var activeSort = BreakpointGrid.CollectionView?.SortDescriptions.FirstOrDefault(sort => sort.PropertyPath == key);
        var direction = activeSort?.Direction == ListSortDirection.Ascending
            ? ListSortDirection.Descending : ListSortDirection.Ascending;
        BindBreakpointRows(rows.ToArray(), [DataGridSortDescription.FromPath(key, direction)]);
    }

    private void BindBreakpointRows(IEnumerable<BreakpointViewModel>? visible, DataGridSortDescription[] sorts)
    {
        var keep = visible?.ToHashSet();
        var selected = BreakpointGrid.SelectedItems.OfType<BreakpointViewModel>()
            .Where(row => keep?.Contains(row) == true).ToArray();
        _visibleBreakpoints = visible;
        if (sorts.Length > 0 && visible is not null)
        {
            // Prepare the sorted view before binding so grid currency cannot pick a replacement row.
            var view = new DataGridCollectionView(visible);
            using (view.DeferRefresh())
            {
                foreach (var sort in sorts)
                {
                    view.SortDescriptions.Add(sort);
                }
            }
            view.MoveCurrentToPosition(-1);
            BreakpointGrid.ItemsSource = view;
        }
        else
        {
            BreakpointGrid.ItemsSource = visible;
        }
        ReplaceBreakpointSelection(selected);
    }

    private bool MatchesBreakpoint(BreakpointViewModel row) => _filterTerms.All(term =>
        Contains(row.Trigger, term) || Contains(row.KindLabel, term) || Contains(row.State, term) ||
        Contains(row.ScopeLabel, term) || Contains(row.Path, term) || Contains(row.ActionLabel, term));

    private static bool Contains(string field, string term) => field.Contains(term, StringComparison.OrdinalIgnoreCase);

    private bool IsVisibleBreakpoint(BreakpointViewModel row) => _visibleBreakpoints?.Contains(row) == true;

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
        else if (BreakpointGrid.IsKeyboardFocusWithin && args.Key == Key.A &&
            args.KeyModifiers is KeyModifiers.Control or KeyModifiers.Meta)
        {
            args.Handled = true;
            SelectShownBreakpoints();
        }
        else if (BreakpointFilterInput.IsFocused && args.KeyModifiers == KeyModifiers.None)
        {
            if (args.Key == Key.Escape && !string.IsNullOrEmpty(BreakpointFilterInput.Text))
            {
                args.Handled = true;
                BreakpointFilterInput.Clear();
            }
            else if (args.Key == Key.Down &&
                BreakpointGrid.CollectionView?.OfType<BreakpointViewModel>().FirstOrDefault() is { } first)
            {
                var selected = BreakpointGrid.SelectedItem as BreakpointViewModel ?? first;
                args.Handled = BreakpointGrid.Focus(NavigationMethod.Tab);
                if (args.Handled)
                {
                    // Focus can restore the grid's previous current row. Apply the intended row afterward.
                    BreakpointGrid.SelectedItem = selected;
                    BreakpointGrid.ScrollIntoView(selected, column: null);
                }
            }
        }
    }
}
