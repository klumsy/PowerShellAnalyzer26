using System.Collections.Specialized;
using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Input;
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
        if (e.PropertyName is nameof(RunspaceTabViewModel.ConsoleTranscript) or nameof(RunspaceTabViewModel.IsBusy))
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

    private void FollowConsoleOutputToBottom()
    {
        var scrollY = Math.Max(ConsoleTranscriptScrollViewer.Extent.Height - ConsoleTranscriptScrollViewer.Viewport.Height, 0);
        ConsoleTranscriptScrollViewer.Offset = new Vector(ConsoleTranscriptScrollViewer.Offset.X, scrollY);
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

    private void ScheduleConsoleFollow()
    {
        _ = Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(FollowConsoleOutputToBottom, Avalonia.Threading.DispatcherPriority.Background);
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
}
