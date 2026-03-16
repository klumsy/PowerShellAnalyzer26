using Avalonia.Controls;
using Avalonia.Input;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class DebuggerToolView : UserControl
{
    public DebuggerToolView()
    {
        InitializeComponent();
    }

    private async void OnWatchExpressionInputKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || DataContext is not MainWindowViewModel viewModel)
        {
            return;
        }

        e.Handled = true;
        if (viewModel.EvaluateWatchExpressionCommand.CanExecute(null))
        {
            await viewModel.EvaluateWatchExpressionCommand.ExecuteAsync(null);
        }
    }
}
