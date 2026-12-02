using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class OutputHistoryComparisonWindow : Window
{
    public OutputHistoryComparisonWindow()
    {
        InitializeComponent();
        Opened += (_, _) =>
        {
            CompareCurrentPicker.Focus();
            (DataContext as OutputHistoryComparisonViewModel)?.Refresh();
        };
        AddHandler(KeyDownEvent, (_, args) =>
        {
            if (args is not { Key: Key.Escape, KeyModifiers: KeyModifiers.None } ||
                CompareBaselinePicker.IsDropDownOpen || CompareCurrentPicker.IsDropDownOpen || CompareMatchPicker.IsDropDownOpen)
                return;
            args.Handled = true;
            Close();
        }, RoutingStrategies.Tunnel);
    }

    private void OnSwapClick(object? sender, RoutedEventArgs e) => (DataContext as OutputHistoryComparisonViewModel)?.Swap();
    private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();
}
