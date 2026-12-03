using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class ExplorerTrashWindow : Window
{
    private CancellationTokenSource? _moving;

    public ExplorerTrashWindow()
    {
        InitializeComponent();
        Opened += (_, _) => Dispatcher.UIThread.Post(() => { if (IsVisible) ExplorerTrashCancel.Focus(); }, DispatcherPriority.Input);
        Closing += (_, e) => e.Cancel |= _moving is not null;
    }

    internal ExplorerTrashWindow(ExplorerTrashReview review) : this() => DataContext = review;

    private async void OnConfirm(object? sender, RoutedEventArgs e)
    {
        if (_moving is not null || !ExplorerTrashConfirm.IsEnabled || DataContext is not ExplorerTrashReview review) return;
        using var move = new CancellationTokenSource();
        _moving = move;
        ExplorerTrashConfirm.IsEnabled = false;
        ExplorerTrashCancel.Content = "Stop";
        ExplorerTrashCancel.Focus();
        ExplorerTrashNotice.IsVisible = true;
        ExplorerTrashError.Text = "Checking the reviewed items before moving them to Trash...";
        string? error;
        try { error = await review.Apply(move.Token); }
        finally
        {
            _moving = null;
            ExplorerTrashCancel.IsEnabled = true;
        }
        if (error is null) Close(true);
        else
        {
            ExplorerTrashError.Text = error;
            ExplorerTrashCancel.Content = "Close";
            ExplorerTrashCancel.Focus();
            ExplorerTrashNotice.BringIntoView();
        }
    }

    private void OnCancel(object? sender, RoutedEventArgs e)
    {
        if (_moving is not { } move) { Close(false); return; }
        ExplorerTrashCancel.IsEnabled = false;
        ExplorerTrashError.Text = "Stopping after the current item...";
        move.Cancel();
    }
}
