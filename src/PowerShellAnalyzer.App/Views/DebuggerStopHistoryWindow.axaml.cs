using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class DebuggerStopHistoryWindow : Window
{
    public DebuggerStopHistoryWindow()
    {
        InitializeComponent();
        Opened += (_, _) => Dispatcher.UIThread.Post(FocusSelectedStop, DispatcherPriority.Loaded);
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e is { Key: Key.Escape, KeyModifiers: KeyModifiers.None })
            {
                e.Handled = true;
                Close();
            }
        }, RoutingStrategies.Tunnel);
    }

    private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();
    private void OnSetBaselineClick(object? sender, RoutedEventArgs e)
    {
        (DataContext as DebuggerStopHistoryViewModel)?.SetBaseline();
        FocusSelectedStop();
    }

    private void OnClearBaselineClick(object? sender, RoutedEventArgs e)
    {
        (DataContext as DebuggerStopHistoryViewModel)?.ClearBaseline();
        FocusSelectedStop();
    }

    private void FocusSelectedStop()
    {
        if (!IsVisible || StopHistoryList.IsKeyboardFocusWithin) return;
        var target = StopHistoryList.SelectedItem is { } selected
            ? StopHistoryList.ContainerFromItem(selected) ?? StopHistoryList : StopHistoryList;
        target.Focus(NavigationMethod.Tab);
    }
}
