using Avalonia.Controls;
using Avalonia.Interactivity;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class BreakpointsWindow : Window
{
    public BreakpointsWindow()
    {
        InitializeComponent();
    }

    private async void OnGoToSourceClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainWindowViewModel viewModel &&
            BreakpointGrid.SelectedItem is LineBreakpointViewModel breakpoint &&
            await viewModel.GoToBreakpointAsync(breakpoint))
        {
            Owner?.Activate();
        }
    }
}
