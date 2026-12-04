using Avalonia.Controls;
using Avalonia.Interactivity;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class ResultChartWindow : Window
{
    public ResultChartWindow()
    {
        InitializeComponent();
        Opened += (_, _) => ResultChartLabel.Focus();
    }

    private void OnCreateChartClick(object? sender, RoutedEventArgs e)
    {
        if ((DataContext as ResultChartDraft)?.CreateSettings() is { } settings)
            Close(settings);
    }

    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close();
    private void OnPreviousWindowClick(object? sender, RoutedEventArgs e) => (DataContext as ResultChartDraft)?.MoveWindow(-1);
    private void OnNextWindowClick(object? sender, RoutedEventArgs e) => (DataContext as ResultChartDraft)?.MoveWindow(1);
}
