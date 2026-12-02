using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class MainWindow
{
    private RecentWorkspaceWindow? _recentWorkspaceWindow;

    private async void OnRecentWorkspaceClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel viewModel || !IsVisible || _isWorkspacePickerOpen) return;
        if (_recentWorkspaceWindow is { } existing)
        {
            existing.Activate();
            return;
        }

        var origin = FocusManager?.GetFocusedElement();
        var window = new RecentWorkspaceWindow(viewModel);
        _recentWorkspaceWindow = window;
        var opened = await window.ShowDialog<bool>(this);
        if (!ReferenceEquals(_recentWorkspaceWindow, window)) return;
        _recentWorkspaceWindow = null;
        Dispatcher.UIThread.Post(() =>
        {
            if (_recentWorkspaceWindow is not null || !IsVisible || !ReferenceEquals(DataContext, viewModel)) return;
            if (opened || origin is not Control { IsEffectivelyVisible: true } control || GetTopLevel(control) != this || !control.Focus())
                DocumentArea.FocusActiveEditor();
        }, DispatcherPriority.Loaded);
    }

    private void CloseRecentWorkspace()
    {
        var window = _recentWorkspaceWindow;
        _recentWorkspaceWindow = null;
        window?.Close();
    }
}
