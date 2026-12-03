using Avalonia.Controls;
using Avalonia.Interactivity;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class MainWindow
{
    private BookmarksWindow? _bookmarksWindow;

    private async void OnBookmarksClick(object? sender, RoutedEventArgs e) => await ShowBookmarksAsync();

    private async Task ShowBookmarksAsync()
    {
        if (DataContext is not MainWindowViewModel owner || !IsVisible) return;
        if (_bookmarksWindow is { } existing)
        {
            existing.Activate();
            return;
        }

        var focus = FocusManager?.GetFocusedElement();
        var window = new BookmarksWindow(owner);
        _bookmarksWindow = window;
        var row = await window.ShowDialog<BookmarkRow?>(this);
        if (!ReferenceEquals(_bookmarksWindow, window)) return;
        _bookmarksWindow = null;
        if (!IsVisible || !ReferenceEquals(DataContext, owner)) return;
        if (row is not null && owner.IsCurrentBookmark(row))
        {
            owner.NavigateToBookmark(row.Document, row.Line);
            return;
        }
        if (focus is Control { IsEffectivelyVisible: true, IsEffectivelyEnabled: true } control && GetTopLevel(control) == this)
            control.Focus();
    }

    private void CloseBookmarks()
    {
        var window = _bookmarksWindow;
        _bookmarksWindow = null;
        window?.Close();
    }
}
