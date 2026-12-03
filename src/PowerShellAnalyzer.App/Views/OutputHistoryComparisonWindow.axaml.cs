using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.Application.Models;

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

    internal static void ShowLiveComparison(Window owner, string baselineFile, ResultSnapshot baseline,
        LiveResultsComparisonCapture current)
    {
        var comparison = new OutputHistoryComparisonViewModel(baselineFile, baseline, current);
        var window = new OutputHistoryComparisonWindow { DataContext = comparison };
        window.Closed += (_, _) => comparison.Dispose();
        window.Show(owner);
    }
}
