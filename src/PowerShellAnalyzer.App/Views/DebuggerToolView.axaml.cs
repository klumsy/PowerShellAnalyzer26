using System.ComponentModel;
using System.Windows.Input;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class DebuggerToolView : UserControl
{
    private const double WideWatchGridWidth = 560;

    public DebuggerToolView()
    {
        InitializeComponent();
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

        flyout.Items.Clear();
        if (flyout.Target?.DataContext is not DebuggerWatchEntryViewModel entry ||
            DataContext is not MainWindowViewModel viewModel)
        {
            if (e is CancelEventArgs cancelEvent)
            {
                cancelEvent.Cancel = true;
            }

            return;
        }

        flyout.Items.Add(WatchAction($"{entry.PinButtonText} Watch", viewModel.TogglePinWatchEntryCommand, entry));
        flyout.Items.Add(WatchAction("Refresh Watch", viewModel.RefreshWatchEntryCommand, entry));
        flyout.Items.Add(WatchAction("Edit Watch", viewModel.EditWatchEntryCommand, entry));
        flyout.Items.Add(WatchAction("Remove Watch", viewModel.RemoveWatchEntryCommand, entry));
    }

    private static MenuItem WatchAction(string label, ICommand command, DebuggerWatchEntryViewModel entry) =>
        new() { Header = label, Command = command, CommandParameter = entry };

    private async void OnWatchExpressionInputKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || DataContext is not MainWindowViewModel viewModel)
        {
            return;
        }

        e.Handled = true;
        if (viewModel.EvaluateWatchExpressionCommand.CanExecute(null))
        {
            await viewModel.EvaluateWatchExpressionCommand.ExecuteAsync(null);
        }
    }
}
