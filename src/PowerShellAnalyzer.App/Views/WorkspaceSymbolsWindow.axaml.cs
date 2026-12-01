using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class WorkspaceSymbolsWindow : Window
{
    public WorkspaceSymbolsWindow()
    {
        InitializeComponent();
        Opened += OnSymbolsOpened;
        Closed += (_, _) => (DataContext as WorkspaceSymbolsViewModel)?.Dispose();
        AddHandler(KeyDownEvent, OnSymbolsKeyDown, RoutingStrategies.Tunnel);
    }

    private async void OnSymbolsOpened(object? sender, EventArgs e)
    {
        SymbolsQuery.Focus();
        if (DataContext is WorkspaceSymbolsViewModel model)
            await model.RefreshAsync();
    }

    private async void OnRefreshClick(object? sender, RoutedEventArgs e)
    {
        SymbolsQuery.Focus();
        if (DataContext is WorkspaceSymbolsViewModel model)
            await model.RefreshAsync();
    }

    private async void OnSymbolsKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers != KeyModifiers.None) return;
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Close();
        }
        else if (SymbolsQuery.IsFocused || SymbolsList.IsKeyboardFocusWithin)
        {
            if (e.Key is Key.Down or Key.Up && SymbolsList.ItemCount > 0)
            {
                e.Handled = true;
                var delta = e.Key == Key.Down ? 1 : -1;
                var index = Math.Clamp(SymbolsList.SelectedIndex + delta, 0, SymbolsList.ItemCount - 1);
                SymbolsList.SelectedIndex = index;
                SymbolsList.ScrollIntoView(index);
            }
            else if (e.Key == Key.Enter)
            {
                e.Handled = true;
                await GoToAsync(SymbolsList.SelectedItem);
            }
        }
    }

    private async void OnGoToClick(object? sender, RoutedEventArgs e) => await GoToAsync(SymbolsList.SelectedItem);
    private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();

    private async void OnSymbolDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (e.Source is Visual source && (source as ListBoxItem ?? source.FindAncestorOfType<ListBoxItem>()) is { } row &&
            ReferenceEquals(row.FindAncestorOfType<ListBox>(), SymbolsList))
            await GoToAsync(row.DataContext);
    }

    private async Task GoToAsync(object? item)
    {
        if (DataContext is WorkspaceSymbolsViewModel model && await model.OpenAsync(item) is { } target && IsVisible)
            Close(target);
    }
}
