using Avalonia.Interactivity;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class WorkbenchSidebarView
{
    private (MainWindowViewModel Owner, string Folder)? _gitFlyoutContext;

    private void OnExplorerGitOpening(object? sender, EventArgs e)
    {
        _gitFlyoutContext = DataContext is MainWindowViewModel owner && Path.IsPathFullyQualified(owner.WorkspaceFolderPath)
            ? (owner, owner.WorkspaceFolderPath) : null;
    }

    private async void OnEnableExplorerGitClick(object? sender, RoutedEventArgs e)
    {
        if (CurrentGitContext() is { } context) await context.Owner.EnableExplorerGitAsync(context.Folder);
    }

    private async void OnRefreshExplorerGitClick(object? sender, RoutedEventArgs e)
    {
        if (CurrentGitContext() is { } context) await context.Owner.RefreshExplorerGitAsync();
    }

    private void OnDisableExplorerGitClick(object? sender, RoutedEventArgs e)
    {
        if (CurrentGitContext() is { } context) context.Owner.DisableExplorerGit();
    }

    private void OnExplorerGitChangesClick(object? sender, RoutedEventArgs e)
    {
        if (CurrentGitContext() is { } context && this.FindAncestorOfType<MainWindow>() is { } window)
        {
            ExplorerGitButton.Flyout?.Hide();
            window.ShowExplorerGitChanges(context.Owner);
        }
    }

    private (MainWindowViewModel Owner, string Folder)? CurrentGitContext() => _gitFlyoutContext is { } context &&
        ReferenceEquals(context.Owner, DataContext) && context.Owner.WorkspaceFolderPath == context.Folder ? context : null;
}
