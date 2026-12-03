using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class MainWindow
{
    private StopRunspacesWindow? _stopRunspacesWindow;

    private async void OnStopAllRunspacesClick(object? sender, RoutedEventArgs e)
    {
        if (!IsVisible || DataContext is not MainWindowViewModel owner) return;
        if (_stopRunspacesWindow is { } open)
        {
            open.Activate();
            return;
        }
        var review = owner.CaptureStopAllReview();
        if (review.Count == 0) return;

        var focus = FocusManager?.GetFocusedElement();
        var current = owner.SelectedRunspace;
        var window = new StopRunspacesWindow(review);
        _stopRunspacesWindow = window;
        var confirmed = await window.ShowDialog<bool>(this);
        if (!ReferenceEquals(_stopRunspacesWindow, window)) return;
        _stopRunspacesWindow = null;
        if (!IsVisible || !ReferenceEquals(DataContext, owner)) return;
        Dispatcher.UIThread.Post(() =>
        {
            if (IsVisible && ReferenceEquals(DataContext, owner) && ReferenceEquals(owner.SelectedRunspace, current) &&
                _stopRunspacesWindow is null && focus is Control { IsEffectivelyVisible: true, IsEffectivelyEnabled: true } control &&
                GetTopLevel(control) == this) control.Focus();
        }, DispatcherPriority.Loaded);
        if (confirmed) await owner.StopReviewedRunspacesAsync(review);
    }

    private void CloseStopRunspacesReview()
    {
        var window = _stopRunspacesWindow;
        _stopRunspacesWindow = null;
        window?.Close();
    }
}
