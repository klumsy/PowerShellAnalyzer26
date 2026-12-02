using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class MainWindow
{
    private bool _explorerTrashInProgress;

    internal async Task ShowExplorerTrashAsync(FileExplorerItemViewModel item)
    {
        if (_explorerTrashInProgress || !IsVisible || DataContext is not MainWindowViewModel owner) return;
        _explorerTrashInProgress = true;
        try
        {
            var review = await owner.ReviewExplorerTrashAsync(item);
            if (review is null || !IsVisible || !ReferenceEquals(DataContext, owner)) return;
            if (await new ExplorerTrashWindow(review).ShowDialog<bool>(this) &&
                IsVisible && ReferenceEquals(DataContext, owner) && owner.IsFileExplorerVisible)
                WorkbenchSidebar.FocusExplorer(owner);
        }
        finally { _explorerTrashInProgress = false; }
    }
}
