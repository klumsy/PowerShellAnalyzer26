using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class DebuggerToolView : UserControl
{
    private const double WideWatchGridWidth = 560;
    private MainWindowViewModel? _watchOwner;

    public DebuggerToolView()
    {
        InitializeComponent();
        ViewLocalValueButton.PropertyChanged += (_, change) =>
        {
            if (change.Property == IsVisibleProperty && !ViewLocalValueButton.IsVisible ||
                change.Property == IsEnabledProperty && !ViewLocalValueButton.IsEnabled)
            {
                ViewLocalValueButton.Flyout?.Hide();
            }
        };
        DataContextChanged += (_, _) =>
        {
            if (this.IsAttachedToVisualTree())
            {
                TrackWatchOwner(DataContext as MainWindowViewModel);
            }
        };
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        TrackWatchOwner(DataContext as MainWindowViewModel);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        TrackWatchOwner(null);
        base.OnDetachedFromVisualTree(e);
    }

    private void TrackWatchOwner(MainWindowViewModel? owner)
    {
        if (_watchOwner is not null)
        {
            _watchOwner.WatchEditRequested -= OnWatchEditRequested;
        }

        _watchOwner = owner;
        if (_watchOwner is not null)
        {
            _watchOwner.WatchEditRequested += OnWatchEditRequested;
        }
    }

    private void OnWatchListSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        if (sender is not DataGrid grid)
        {
            return;
        }

        var isWide = e.NewSize.Width >= WideWatchGridWidth;
        if (grid.Classes.Contains("wide-watch") == isWide)
        {
            return;
        }

        grid.Classes.Set("wide-watch", isWide);
        // Only the secondary metadata columns move; the primary cells and selection stay in place.
        foreach (var column in grid.Columns.OfType<DataGridTextColumn>())
        {
            column.IsVisible = isWide;
        }
    }

    private void OnWatchRowActionsLoaded(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Flyout: MenuFlyout flyout })
        {
            // A recycled grid cell can be loaded more than once.
            flyout.Opening -= OnWatchActionsOpening;
            flyout.Opening += OnWatchActionsOpening;
        }
    }

    private void OnWatchActionsOpening(object? sender, EventArgs e)
    {
        if (sender is not MenuFlyout flyout)
        {
            return;
        }

        if (flyout.Target?.DataContext is not DebuggerWatchEntryViewModel entry ||
            DataContext is not MainWindowViewModel viewModel)
        {
            if (e is CancelEventArgs cancelEvent)
            {
                cancelEvent.Cancel = true;
            }

            return;
        }

        // The presenter can already exist when Opening fires. Keep its items and bind the recycled row's commands.
        foreach (var item in flyout.Items.OfType<MenuItem>())
        {
            item.CommandParameter = entry;
            item.Command = item.Name switch
            {
                "PinWatchAction" => viewModel.TogglePinWatchEntryCommand,
                "RefreshWatchAction" => viewModel.RefreshWatchEntryCommand,
                "EditWatchAction" => viewModel.EditWatchEntryCommand,
                "RemoveWatchAction" => viewModel.RemoveWatchEntryCommand,
                _ => null
            };
            if (item.Name == "PinWatchAction")
            {
                item.Header = $"{entry.PinButtonText} Watch";
            }
        }
    }

    private void OnWatchEditRequested(RunspaceTabViewModel runspace, DebuggerWatchEntryViewModel entry)
    {
        // Wait for the bindings and the flyout's return-focus behavior.
        Dispatcher.UIThread.Post(() =>
        {
            if (ReferenceEquals(runspace.EditingWatchEntry, entry) &&
                ReferenceEquals(_watchOwner?.SelectedRunspace, runspace) &&
                WatchExpressionInputBox.IsEffectivelyVisible)
            {
                WatchExpressionInputBox.BringIntoView();
                WatchExpressionInputBox.Focus();
                WatchExpressionInputBox.SelectAll();
            }
        }, DispatcherPriority.Background);
    }

    private async void OnWatchExpressionInputKeyDown(object? sender, KeyEventArgs e)
    {
        if (DataContext is not MainWindowViewModel viewModel)
        {
            return;
        }

        if (e.Key == Key.Escape)
        {
            e.Handled = viewModel.CancelWatchEdit();
        }
        else if (e.Key == Key.Enter)
        {
            e.Handled = true;
            if (viewModel.EvaluateWatchExpressionCommand.CanExecute(null))
            {
                await viewModel.EvaluateWatchExpressionCommand.ExecuteAsync(null);
            }
        }
    }
}
