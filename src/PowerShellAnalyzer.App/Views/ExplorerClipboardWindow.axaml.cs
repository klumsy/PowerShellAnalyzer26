using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class ExplorerClipboardWindow : Window
{
    private CancellationTokenSource? _copy;

    public ExplorerClipboardWindow()
    {
        InitializeComponent();
        Opened += (_, _) => Dispatcher.UIThread.Post(() => { if (IsVisible) ClipboardImportCancel.Focus(); }, DispatcherPriority.Input);
        Closing += (_, e) =>
        {
            if (_copy is null) return;
            e.Cancel = true;
            _copy.Cancel();
        };
    }

    internal ExplorerClipboardWindow(ExplorerClipboardReview review) : this() => DataContext = review;

    private async void OnCopy(object? sender, RoutedEventArgs e)
    {
        if (_copy is not null || !ClipboardImportCopy.IsEnabled || DataContext is not ExplorerClipboardReview review) return;
        using var request = new CancellationTokenSource();
        _copy = request;
        ClipboardImportCopy.IsEnabled = false;
        ClipboardImportCancel.Content = "Stop";
        ClipboardImportCancel.Focus();
        ClipboardImportNotice.IsVisible = true;
        ClipboardImportNotice.Text = "Checking the destination and copying approved items...";
        string? issue;
        try { issue = await review.Apply(request.Token); }
        finally { _copy = null; }
        if (issue is null) Close(true);
        else
        {
            ClipboardImportNotice.Text = issue;
            ClipboardImportCancel.Content = "Close";
            ClipboardImportCancel.IsEnabled = true;
            ClipboardImportCancel.Focus();
        }
    }

    private void OnCancel(object? sender, RoutedEventArgs e)
    {
        if (_copy is not { } request) { Close(false); return; }
        request.Cancel();
        ClipboardImportNotice.Text = "Stopping import...";
        ClipboardImportCancel.IsEnabled = false;
    }
}
