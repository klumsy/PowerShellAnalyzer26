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
        if (e.KeyModifiers != KeyModifiers.None && e.Key != Key.Enter)
        {
            return;
        }

        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Close(false);
            return;
        }

        var activeList = QuickOpenSymbols.IsVisible ? QuickOpenSymbols : QuickOpenResults;
        if (!QuickOpenQuery.IsKeyboardFocusWithin && !activeList.IsKeyboardFocusWithin)
        {
            return;
        }

        if (e.Key is Key.Up or Key.Down)
        {
            e.Handled = true;
            if (activeList.ItemCount > 0)
            {
                var delta = e.Key == Key.Down ? 1 : -1;
                var index = Math.Clamp(activeList.SelectedIndex + delta, 0, activeList.ItemCount - 1);
                activeList.SelectedIndex = index;
                activeList.ScrollIntoView(index);
            }
        }
        else if (e.Key == Key.Enter && e.KeyModifiers is KeyModifiers.None or KeyModifiers.Shift or KeyModifiers.Alt)
        {
            e.Handled = true;
            await ApplySelectionAsync(e.KeyModifiers switch
            {
                KeyModifiers.Shift => WorkspaceQuickOpenAction.Preview,
                KeyModifiers.Alt => WorkspaceQuickOpenAction.Reveal,
                _ => WorkspaceQuickOpenAction.Open
            });
        }
    }

    private async void OnResultDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (e.Source is Control control && (control is ListBoxItem || control.FindAncestorOfType<ListBoxItem>() is not null))
        {
            await ApplySelectionAsync(WorkspaceQuickOpenAction.Open);
        }
    }

    private async void OnOpenClick(object? sender, RoutedEventArgs e) => await ApplySelectionAsync(WorkspaceQuickOpenAction.Open);
    private async void OnPreviewClick(object? sender, RoutedEventArgs e) => await ApplySelectionAsync(WorkspaceQuickOpenAction.Preview);
    private async void OnRevealClick(object? sender, RoutedEventArgs e) => await ApplySelectionAsync(WorkspaceQuickOpenAction.Reveal);

    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close(false);

    private async Task ApplySelectionAsync(WorkspaceQuickOpenAction action)
    {
        if (DataContext is WorkspaceQuickOpenViewModel viewModel)
        {
            var token = _lifetime.Token;
            var wasPickingSymbol = viewModel.IsPickingSymbol;
            var opened = await viewModel.ApplySelectedAsync(action, token);
            if (!token.IsCancellationRequested && (opened || !viewModel.IsCurrent))
            {
                Close(opened);
            }
            else if (!token.IsCancellationRequested && wasPickingSymbol != viewModel.IsPickingSymbol)
            {
                QuickOpenQuery.Focus();
            }
        }
    }
}
