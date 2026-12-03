using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class QuickWatchWindow : Window
{
    public QuickWatchWindow()
    {
        InitializeComponent();
        QuickWatchCompletion.Configure(QuickWatchExpressionInput, () => (DataContext as QuickWatchViewModel)?.CaptureCompletion());
        Opened += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            if (IsVisible)
            {
                QuickWatchExpressionInput.Focus();
                QuickWatchExpressionInput.SelectAll();
            }
        }, DispatcherPriority.Input);
        AddHandler(KeyDownEvent, OnQuickWatchKeyDown, RoutingStrategies.Tunnel);
    }

    private async void OnQuickWatchKeyDown(object? sender, KeyEventArgs e)
    {
        if (await QuickWatchCompletion.HandleKeyAsync(e)) return;
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Close();
        }
        else if (e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.None &&
            QuickWatchExpressionInput.IsKeyboardFocusWithin && DataContext is QuickWatchViewModel quickWatch)
        {
            e.Handled = true;
            if (quickWatch.EvaluateCommand.CanExecute(null))
            {
                await quickWatch.EvaluateCommand.ExecuteAsync(null);
            }
        }
    }

    private async void OnEvaluationActionClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is QuickWatchViewModel quickWatch)
        {
            if (quickWatch.IsInterruptibleEvaluation)
            {
                await quickWatch.InterruptEvaluationAsync();
            }
            else if (quickWatch.EvaluateCommand.CanExecute(null))
            {
                await quickWatch.EvaluateCommand.ExecuteAsync(null);
            }
        }
    }

    private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();
}
