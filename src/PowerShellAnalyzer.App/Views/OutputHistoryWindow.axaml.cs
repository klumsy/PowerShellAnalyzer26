using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class OutputHistoryWindow : Window
{
    private OutputHistoryComparisonWindow? _comparison;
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

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        base.OnClosing(e);
        if (!e.Cancel) _comparison?.Close();
    }

    private async void OnCompareClick(object? sender, RoutedEventArgs e)
    {
        if (_comparison is not null || DataContext is not OutputHistoryViewModel { CanCompareRuns: true } history) return;
        using var model = new OutputHistoryComparisonViewModel(history.Runs, history.SelectedRun);
        var dialog = _comparison = new OutputHistoryComparisonWindow { DataContext = model };
        try { await dialog.ShowDialog(this); }
        finally
        {
            _comparison = null;
            if (IsVisible) OutputHistoryCompare.Focus();
        }
    }
}
