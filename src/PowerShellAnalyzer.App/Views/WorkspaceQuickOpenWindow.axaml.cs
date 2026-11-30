using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class WorkspaceQuickOpenWindow : Window
{
    private readonly CancellationTokenSource _lifetime = new();

    public WorkspaceQuickOpenWindow()
    {
        InitializeComponent();
        AddHandler(KeyDownEvent, OnQuickOpenKeyDown, RoutingStrategies.Tunnel);
        Opened += OnOpened;
        Closed += (_, _) =>
        {
            _lifetime.Cancel();
            _lifetime.Dispose();
        };
    }

    private async void OnOpened(object? sender, EventArgs e)
    {
        QuickOpenQuery.Focus();
        if (DataContext is WorkspaceQuickOpenViewModel viewModel)
        {
            var token = _lifetime.Token;
            await viewModel.LoadAsync(token);
            if (!token.IsCancellationRequested && !viewModel.IsCurrent)
            {
                Close(false);
            }
        }
    }

    private async void OnQuickOpenKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers != KeyModifiers.None)
        {
            return;
        }

        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Close(false);
            return;
        }

        if (!QuickOpenQuery.IsKeyboardFocusWithin && !QuickOpenResults.IsKeyboardFocusWithin)
        {
            return;
        }

        if (e.Key is Key.Up or Key.Down)
        {
            e.Handled = true;
            if (QuickOpenResults.ItemCount > 0)
            {
                var delta = e.Key == Key.Down ? 1 : -1;
                var index = Math.Clamp(QuickOpenResults.SelectedIndex + delta, 0, QuickOpenResults.ItemCount - 1);
                QuickOpenResults.SelectedIndex = index;
                QuickOpenResults.ScrollIntoView(index);
            }
        }
        else if (e.Key == Key.Enter)
        {
            e.Handled = true;
            await OpenSelectionAsync();
        }
    }

    private async void OnResultDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (e.Source is Control control && (control is ListBoxItem || control.FindAncestorOfType<ListBoxItem>() is not null))
        {
            await OpenSelectionAsync();
        }
    }

    private async void OnOpenClick(object? sender, RoutedEventArgs e) => await OpenSelectionAsync();

    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close(false);

    private async Task OpenSelectionAsync()
    {
        if (DataContext is WorkspaceQuickOpenViewModel viewModel)
        {
            var token = _lifetime.Token;
            var opened = await viewModel.OpenSelectedAsync(token);
            if (!token.IsCancellationRequested && (opened || !viewModel.IsCurrent))
            {
                Close(opened);
            }
        }
    }
}
