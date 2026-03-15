using System.Collections.Specialized;
using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class RunspaceWorkspaceView : UserControl
{
    private MainWindowViewModel? _viewModel;
    private RunspaceTabViewModel? _trackedRunspace;

    public RunspaceWorkspaceView()
    {
        InitializeComponent();
        CommandBox.KeyDown += OnCommandBoxKeyDown;
        TranscriptHistoryList.SelectionChanged += OnTranscriptHistorySelectionChanged;
        TranscriptHistoryList.AddHandler(KeyDownEvent, OnTranscriptHistoryKeyDown, RoutingStrategies.Tunnel, handledEventsToo: true);
        ProviderTree.DoubleTapped += OnProviderTreeDoubleTapped;
        ProviderTree.AddHandler(KeyDownEvent, OnProviderTreeKeyDown, RoutingStrategies.Tunnel, handledEventsToo: true);
        ProviderChildList.DoubleTapped += OnProviderChildListDoubleTapped;
        ProviderChildList.AddHandler(KeyDownEvent, OnProviderChildListKeyDown, RoutingStrategies.Tunnel, handledEventsToo: true);
        SuggestionList.DoubleTapped += OnSuggestionListDoubleTapped;
        SuggestionList.KeyDown += OnSuggestionListKeyDown;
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
            _trackedRunspace.PropertyChanged -= OnTrackedRunspacePropertyChanged;
            _trackedRunspace.TranscriptBlocks.CollectionChanged -= OnTranscriptBlocksChanged;
            foreach (var block in _trackedRunspace.TranscriptBlocks)
            {
                DetachTranscriptBlock(block);
            }
        }

        _trackedRunspace = runspace;

        if (_trackedRunspace is not null)
        {
            _trackedRunspace.VisibleResultColumns.CollectionChanged += OnVisibleResultColumnsChanged;
            _trackedRunspace.PropertyChanged += OnTrackedRunspacePropertyChanged;
            _trackedRunspace.TranscriptBlocks.CollectionChanged += OnTranscriptBlocksChanged;
            foreach (var block in _trackedRunspace.TranscriptBlocks)
            {
                AttachTranscriptBlock(block);
            }
        }

        RebuildResultGridColumns();
        FollowConsoleOutputToBottom();
    }

    private void OnVisibleResultColumnsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        RebuildResultGridColumns();
    }

    private void OnTrackedRunspacePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(RunspaceTabViewModel.ConsoleTranscript)
            or nameof(RunspaceTabViewModel.IsBusy)
            or nameof(RunspaceTabViewModel.SelectedTranscriptBlock))
        {
            ScheduleConsoleFollow();
        }
    }

    private void OnTranscriptBlocksChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.OldItems is not null)
        {
            foreach (var item in e.OldItems.OfType<ConsoleTranscriptBlockViewModel>())
            {
                DetachTranscriptBlock(item);
            }
        }

        if (e.NewItems is not null)
        {
            foreach (var item in e.NewItems.OfType<ConsoleTranscriptBlockViewModel>())
            {
                AttachTranscriptBlock(item);
            }
        }

        ScheduleConsoleFollow();
    }

    private void RebuildResultGridColumns()
    {
        ResultsGrid.Columns.Clear();

        if (_trackedRunspace is null)
        {
            return;
        }

        foreach (var column in _trackedRunspace.VisibleResultColumns)
        {
            ResultsGrid.Columns.Add(new DataGridTextColumn
            {
                Header = column,
                Binding = new Binding($"[{column}]")
            });
        }
    }

    public bool FocusCommandEntry()
    {
        CommandBox.Focus();
        return CommandBox.IsFocused;
    }

    public bool FocusTranscriptHistory(bool latest = false)
    {
        if (_trackedRunspace is null)
        {
            return false;
        }

        if (latest)
        {
            _trackedRunspace.SelectLatestTranscriptBlock();
        }

        TranscriptHistoryList.Focus();
        BringSelectedTranscriptBlockIntoView();
        return TranscriptHistoryList.IsFocused;
    }

    public Task OpenSelectedProviderAsync()
    {
        return HandleProviderOpenGestureAsync(fromChildList: false);
    }

    public Task OpenSelectedProviderChildAsync()
    {
        return HandleProviderOpenGestureAsync(fromChildList: true);
    }

    private void FollowConsoleOutputToBottom()
    {
        var scrollViewer = FindTranscriptScrollViewer();
        if (scrollViewer is null)
        {
            return;
        }

        var scrollY = Math.Max(scrollViewer.Extent.Height - scrollViewer.Viewport.Height, 0);
        scrollViewer.Offset = new Vector(scrollViewer.Offset.X, scrollY);
    }

    private ScrollViewer? FindTranscriptScrollViewer()
    {
        return TranscriptHistoryList.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault();
    }

    private void AttachTranscriptBlock(ConsoleTranscriptBlockViewModel block)
    {
        block.PropertyChanged += OnTranscriptBlockPropertyChanged;
        block.Entries.CollectionChanged += OnTranscriptEntriesChanged;
    }

    private void DetachTranscriptBlock(ConsoleTranscriptBlockViewModel block)
    {
        block.PropertyChanged -= OnTranscriptBlockPropertyChanged;
        block.Entries.CollectionChanged -= OnTranscriptEntriesChanged;
    }

    private void OnTranscriptBlockPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ConsoleTranscriptBlockViewModel.IsExpanded)
            or nameof(ConsoleTranscriptBlockViewModel.CompletionPromptText)
            or nameof(ConsoleTranscriptBlockViewModel.CommandText)
            or nameof(ConsoleTranscriptBlockViewModel.PromptText))
        {
            ScheduleConsoleFollow();
        }
    }

    private void OnTranscriptEntriesChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        ScheduleConsoleFollow();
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

    private void ScheduleConsoleFollow()
    {
        _ = Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() =>
        {
            if (_trackedRunspace?.SelectedTranscriptBlock is null ||
                ReferenceEquals(_trackedRunspace.SelectedTranscriptBlock, _trackedRunspace.TranscriptBlocks.LastOrDefault()))
            {
                FollowConsoleOutputToBottom();
            }
            else
            {
                BringSelectedTranscriptBlockIntoView();
            }
        }, Avalonia.Threading.DispatcherPriority.Background);
    }

    private async void OnCommandBoxKeyDown(object? sender, KeyEventArgs e)
    {
        if (DataContext is not MainWindowViewModel viewModel)
        {
            return;
        }

        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            if (viewModel.RunCommandCommand.CanExecute(null))
            {
                await viewModel.RunCommandCommand.ExecuteAsync(null);
            }

            return;
        }

        if (e.Key == Key.Tab)
        {
            e.Handled = viewModel.TryApplySelectedCommandSuggestion();
            return;
        }

        if (e.Key == Key.Up)
        {
            e.Handled = viewModel.TryMoveCommandHistory(-1);
        }
        else if (e.Key == Key.Down)
        {
            e.Handled = viewModel.TryMoveCommandHistory(1);
        }
    }

    private void OnSuggestionListDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (DataContext is MainWindowViewModel viewModel)
        {
            viewModel.TryApplySelectedCommandSuggestion();
        }
    }

    private void OnSuggestionListKeyDown(object? sender, KeyEventArgs e)
    {
        if (DataContext is not MainWindowViewModel viewModel)
        {
            return;
        }

        if (e.Key is Key.Enter or Key.Tab)
        {
            e.Handled = viewModel.TryApplySelectedCommandSuggestion();
        }
    }

    private void OnTranscriptHistorySelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_trackedRunspace is not null)
        {
            _trackedRunspace.SelectTranscriptBlock(TranscriptHistoryList.SelectedItem as ConsoleTranscriptBlockViewModel);
        }

        BringSelectedTranscriptBlockIntoView();
    }

    private void BringSelectedTranscriptBlockIntoView()
    {
        if (_trackedRunspace?.SelectedTranscriptBlock is null)
        {
            return;
        }

        TranscriptHistoryList.ScrollIntoView(_trackedRunspace.SelectedTranscriptBlock);
    }

    private void OnTranscriptToggleClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: ConsoleTranscriptBlockViewModel block } && _trackedRunspace is not null)
        {
            _trackedRunspace.SelectTranscriptBlock(block);
            block.IsExpanded = !block.IsExpanded;
            BringSelectedTranscriptBlockIntoView();
            e.Handled = true;
        }
    }

    private void OnTranscriptHistoryKeyDown(object? sender, KeyEventArgs e)
    {
        if (DataContext is not MainWindowViewModel viewModel)
        {
            return;
        }

        switch (e.Key)
        {
            case Key.Up:
                e.Handled = viewModel.TryMoveTranscriptHistory(-1);
                break;
            case Key.Down:
                e.Handled = viewModel.TryMoveTranscriptHistory(1);
                break;
            case Key.Left:
                e.Handled = viewModel.TryCollapseSelectedTranscriptHistory();
                break;
            case Key.Right:
                e.Handled = viewModel.TryExpandSelectedTranscriptHistory();
                break;
            case Key.Home:
                e.Handled = viewModel.TryFocusOldestTranscriptHistory();
                break;
            case Key.End:
                e.Handled = viewModel.TryFocusLatestTranscriptHistory();
                break;
            case Key.Enter:
                e.Handled = viewModel.TryToggleSelectedTranscriptHistory();
                break;
        }

        if (e.Handled)
        {
            BringSelectedTranscriptBlockIntoView();
        }
    }
}
