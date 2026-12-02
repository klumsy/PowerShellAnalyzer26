using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;

namespace PowerShellAnalyzer.App.Views;

public partial class OutputHistoryWindow : Window
{
    public OutputHistoryWindow()
    {
        InitializeComponent();
        Opened += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            if (IsVisible && !RecordedRunList.IsKeyboardFocusWithin)
            {
                var target = RecordedRunList.SelectedItem is { } selected
                    ? RecordedRunList.ContainerFromItem(selected) ?? RecordedRunList : RecordedRunList;
                target.Focus(NavigationMethod.Tab);
            }
        }, DispatcherPriority.Loaded);
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e is not { Key: Key.Escape, KeyModifiers: KeyModifiers.None }) return;
            e.Handled = true;
            Close();
        }, RoutingStrategies.Tunnel);
    }

    private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();
}
