using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class BookmarksWindow : Window
{
    private readonly MainWindowViewModel? _owner;
    private BookmarkRow[] _rows = [];

    public BookmarksWindow() : this(null) { }

    internal BookmarksWindow(MainWindowViewModel? owner)
    {
        _owner = owner;
        InitializeComponent();
        Refresh();
        Opened += (_, _) => BookmarkQuery.Focus();
        AddHandler(KeyDownEvent, OnBookmarkKeyDown, RoutingStrategies.Tunnel);
    }

    private void Refresh(int keepIndex = 0)
    {
        _rows = _owner?.ReadBookmarkRows() ?? [];
        ApplyFilter(keepIndex);
    }

    private void ApplyFilter(int index)
    {
        var query = BookmarkQuery.Text?.Trim() ?? string.Empty;
        var matches = query.Length == 0 ? _rows : _rows.Where(row =>
            row.Location.Contains(query, StringComparison.OrdinalIgnoreCase) ||
            row.Path.Contains(query, StringComparison.OrdinalIgnoreCase) ||
            row.Preview.Contains(query, StringComparison.OrdinalIgnoreCase)).ToArray();
        BookmarkChoices.ItemsSource = matches;
        BookmarkChoices.SelectedIndex = matches.Length == 0 ? -1 : Math.Clamp(index, 0, matches.Length - 1);
        if (BookmarkChoices.SelectedItem is { } selected) BookmarkChoices.ScrollIntoView(selected);
        BookmarkStatus.Text = _rows.Length == 0 ? "No bookmarks. Use Ctrl+F2 in an editor to set one." :
            matches.Length == 0 ? "No bookmarks match this filter." : $"{matches.Length:N0} of {_rows.Length:N0} bookmarks";
        UpdateActions();
    }

    private void OnQueryChanged(object? sender, TextChangedEventArgs e)
    {
        if (BookmarkChoices is not null && BookmarkStatus is not null) ApplyFilter(0);
    }

    private void OnSelectionChanged(object? sender, SelectionChangedEventArgs e) => UpdateActions();

    private void UpdateActions()
    {
        if (OpenBookmark is not null && RemoveBookmark is not null)
            OpenBookmark.IsEnabled = RemoveBookmark.IsEnabled = BookmarkChoices.SelectedItem is BookmarkRow;
    }

    private void OnBookmarkKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers != KeyModifiers.None) return;
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Close(null);
        }
        else if (e.Key == Key.Enter && e.Source is not Button)
        {
            e.Handled = true;
            Go();
        }
        else if (BookmarkQuery.IsFocused && e.Key is Key.Up or Key.Down && BookmarkChoices.ItemCount > 0)
        {
            e.Handled = true;
            BookmarkChoices.SelectedIndex = Math.Clamp(BookmarkChoices.SelectedIndex + (e.Key == Key.Up ? -1 : 1),
                0, BookmarkChoices.ItemCount - 1);
            if (BookmarkChoices.SelectedItem is { } selected) BookmarkChoices.ScrollIntoView(selected);
        }
    }

    private void OnDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (e.Source is Control control && control.FindAncestorOfType<ListBoxItem>(includeSelf: true) is { } row &&
            row.DataContext == BookmarkChoices.SelectedItem)
            Go();
    }

    private void OnGoClick(object? sender, RoutedEventArgs e) => Go();

    private void Go()
    {
        if (BookmarkChoices.SelectedItem is not BookmarkRow row) return;
        if (_owner?.IsCurrentBookmark(row) == true) Close(row);
        else RefreshAfterChange();
    }

    private void OnRemoveClick(object? sender, RoutedEventArgs e)
    {
        if (BookmarkChoices.SelectedItem is not BookmarkRow row) return;
        if (_owner?.IsCurrentBookmark(row) != true)
        {
            RefreshAfterChange();
            return;
        }
        row.Document.BookmarkLines.Remove(row.Line);
        Refresh(BookmarkChoices.SelectedIndex);
        BookmarkQuery.Focus();
    }

    private void RefreshAfterChange()
    {
        Refresh(BookmarkChoices.SelectedIndex);
        BookmarkStatus.Text = "The source changed. Review the refreshed bookmarks.";
    }
}
