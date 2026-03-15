using System.Collections.Specialized;
using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class WorkbenchSidebarView : UserControl
{
    private MainWindowViewModel? _viewModel;
    private RunspaceTabViewModel? _trackedRunspace;

    public WorkbenchSidebarView()
    {
        InitializeComponent();
        SidebarProviderTree.DoubleTapped += OnProviderTreeDoubleTapped;
        SidebarProviderTree.AddHandler(KeyDownEvent, OnProviderTreeKeyDown, RoutingStrategies.Tunnel, handledEventsToo: true);
        SidebarProviderChildList.DoubleTapped += OnProviderChildListDoubleTapped;
        SidebarProviderChildList.AddHandler(KeyDownEvent, OnProviderChildListKeyDown, RoutingStrategies.Tunnel, handledEventsToo: true);
        DataContextChanged += OnDataContextChanged;
    }

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        if (_viewModel is not null)
        {
            _viewModel.PropertyChanged -= OnMainWindowPropertyChanged;
        }

        _viewModel = DataContext as MainWindowViewModel;
        if (_viewModel is not null)
        {
            _viewModel.PropertyChanged += OnMainWindowPropertyChanged;
        }

        AttachToRunspace(_viewModel?.SelectedRunspace);
    }

    private void OnMainWindowPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainWindowViewModel.SelectedRunspace))
        {
            AttachToRunspace(_viewModel?.SelectedRunspace);
        }
    }

    private void AttachToRunspace(RunspaceTabViewModel? runspace)
    {
        if (ReferenceEquals(_trackedRunspace, runspace))
        {
            return;
        }

        if (_trackedRunspace is not null)
        {
            _trackedRunspace.VisibleResultColumns.CollectionChanged -= OnVisibleResultColumnsChanged;
        }

        _trackedRunspace = runspace;

        if (_trackedRunspace is not null)
        {
            _trackedRunspace.VisibleResultColumns.CollectionChanged += OnVisibleResultColumnsChanged;
        }

        RebuildResultGridColumns();
    }

    private void OnVisibleResultColumnsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        RebuildResultGridColumns();
    }

    private void RebuildResultGridColumns()
    {
        SidebarResultsGrid.Columns.Clear();

        if (_trackedRunspace is null)
        {
            return;
        }

        foreach (var column in _trackedRunspace.VisibleResultColumns)
        {
            SidebarResultsGrid.Columns.Add(new DataGridTextColumn
            {
                Header = column,
                Binding = new Binding($"[{column}]")
            });
        }
    }

    public Task OpenSelectedProviderAsync()
    {
        return HandleProviderOpenGestureAsync(fromChildList: false);
    }

    public Task OpenSelectedProviderChildAsync()
    {
        return HandleProviderOpenGestureAsync(fromChildList: true);
    }

    private async void OnProviderTreeDoubleTapped(object? sender, RoutedEventArgs e)
    {
        await HandleProviderOpenGestureAsync(fromChildList: false).ConfigureAwait(false);
    }

    private async void OnProviderChildListDoubleTapped(object? sender, RoutedEventArgs e)
    {
        await HandleProviderOpenGestureAsync(fromChildList: true).ConfigureAwait(false);
    }

    private async void OnProviderTreeKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            await HandleProviderOpenGestureAsync(fromChildList: false).ConfigureAwait(false);
        }
    }

    private async void OnProviderChildListKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            await HandleProviderOpenGestureAsync(fromChildList: true).ConfigureAwait(false);
        }
    }

    private async Task HandleProviderOpenGestureAsync(bool fromChildList)
    {
        if (_viewModel?.SelectedRunspace is null)
        {
            return;
        }

        var provider = fromChildList
            ? _viewModel.SelectedRunspace.SelectedProviderChild
            : _viewModel.SelectedRunspace.SelectedProvider;

        if (provider is null || provider.IsPlaceholder)
        {
            return;
        }

        if (provider.IsContainer)
        {
            provider.IsExpanded = !provider.IsExpanded;
            return;
        }

        if (provider.CanOpenInEditor && _viewModel.OpenSelectedProviderItemCommand.CanExecute(null))
        {
            if (fromChildList)
            {
                _viewModel.SelectedRunspace.SelectedProvider = provider;
            }

            await _viewModel.OpenSelectedProviderItemCommand.ExecuteAsync(null);
        }
    }
}
