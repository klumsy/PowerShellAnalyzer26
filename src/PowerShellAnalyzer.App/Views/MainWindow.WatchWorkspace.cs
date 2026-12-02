using Avalonia.Interactivity;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class MainWindow
{
    private WatchWorkspaceWindow? _watchWorkspaceWindow;

    private async void OnWatchWorkspaceClick(object? sender, RoutedEventArgs e)
    {
        if (!IsVisible || _watchWorkspaceWindow is not null ||
            DataContext is not MainWindowViewModel { CanChangeWatchWorkspace: true } workspace) return;
        var remember = !workspace.HasSavedWatchWorkspace;
        var dialog = _watchWorkspaceWindow = new WatchWorkspaceWindow(remember);
        try
        {
            if (await dialog.ShowDialog<bool>(this) && IsVisible && ReferenceEquals(DataContext, workspace))
                await workspace.ChangeWatchWorkspaceAsync(remember);
        }
        finally
        {
            if (ReferenceEquals(_watchWorkspaceWindow, dialog)) _watchWorkspaceWindow = null;
        }
    }
}
