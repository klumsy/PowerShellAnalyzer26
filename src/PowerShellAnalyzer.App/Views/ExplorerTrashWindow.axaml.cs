using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class ExplorerTrashWindow : Window
{
    private bool _moving;

    public ExplorerTrashWindow()
    {
        InitializeComponent();
        Opened += (_, _) => Dispatcher.UIThread.Post(() => { if (IsVisible) ExplorerTrashCancel.Focus(); }, DispatcherPriority.Input);
        Closing += (_, e) => e.Cancel |= _moving;
    }

    internal ExplorerTrashWindow(ExplorerTrashReview review) : this() => DataContext = review;

    private async void OnConfirm(object? sender, RoutedEventArgs e)
    {
        if (_moving || DataContext is not ExplorerTrashReview review) return;
        _moving = true;
        ExplorerTrashConfirm.IsEnabled = ExplorerTrashCancel.IsEnabled = false;
        ExplorerTrashError.IsVisible = false;
        string? error;
        try { error = await review.Apply(); }
        finally
        {
            _moving = false;
            ExplorerTrashConfirm.IsEnabled = ExplorerTrashCancel.IsEnabled = true;
        }
        if (error is null) Close(true);
        else
        {
            ExplorerTrashError.Text = error;
            ExplorerTrashError.IsVisible = true;
            ExplorerTrashCancel.Focus();
        }
    }

    private void OnCancel(object? sender, RoutedEventArgs e) => Close(false);
}
