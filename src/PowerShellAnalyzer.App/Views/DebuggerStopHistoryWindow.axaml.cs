using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;

namespace PowerShellAnalyzer.App.Views;

public partial class DebuggerStopHistoryWindow : Window
{
    public DebuggerStopHistoryWindow()
    {
        InitializeComponent();
        Opened += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            if (IsVisible && !StopHistoryList.IsKeyboardFocusWithin)
            {
                var target = StopHistoryList.SelectedItem is { } selected
                    ? StopHistoryList.ContainerFromItem(selected) ?? StopHistoryList : StopHistoryList;
                target.Focus(NavigationMethod.Tab);
            }
        }, DispatcherPriority.Loaded);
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
}
