using Avalonia.Interactivity;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class MainWindow
{
    private ExplorerGitChangesWindow? _explorerGitChangesWindow;

    private void OnExplorerGitChangesClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainWindowViewModel owner) ShowExplorerGitChanges(owner);
    }

    internal void ShowExplorerGitChanges(MainWindowViewModel owner)
    {
        if (!IsVisible || !ReferenceEquals(DataContext, owner) || !owner.ExplorerGitEnabled) return;
        if (_explorerGitChangesWindow is { } open)
        {
            open.Activate();
            return;
        }
        var window = _explorerGitChangesWindow = new ExplorerGitChangesWindow(owner);
        window.Closed += (_, _) =>
        {
            if (ReferenceEquals(_explorerGitChangesWindow, window)) _explorerGitChangesWindow = null;
        };
        window.Show(this);
    }
}
