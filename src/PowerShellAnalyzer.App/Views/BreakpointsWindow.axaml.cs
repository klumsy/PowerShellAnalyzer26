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

    private async void OnEditConditionClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainWindowViewModel { SelectedRunspace: { CanManageLineBreakpoints: true } runspace } viewModel &&
            BreakpointGrid.SelectedItem is LineBreakpointViewModel { CanEditCondition: true } breakpoint &&
            runspace.LineBreakpoints.Contains(breakpoint))
        {
            var dialog = new BreakpointConditionWindow(runspace, breakpoint,
                expression => viewModel.ApplyBreakpointConditionAsync(runspace, breakpoint, expression));
            await dialog.ShowDialog(this);
            if (IsVisible)
            {
                EditBreakpointConditionButton.Focus();
            }
        }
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
