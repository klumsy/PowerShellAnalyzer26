using Avalonia.Interactivity;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class RunspaceWorkspaceView
{
    private void OnRestoreAutomaticChartClick(object? sender, RoutedEventArgs e) =>
        (DataContext as MainWindowViewModel)?.RestoreAutomaticChart();
}
