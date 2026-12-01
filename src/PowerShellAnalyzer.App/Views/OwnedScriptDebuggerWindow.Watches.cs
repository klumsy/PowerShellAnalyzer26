using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;

namespace PowerShellAnalyzer.App.Views;

public partial class OwnedScriptDebuggerWindow
{
    private void ConfigureOwnedWatches()
    {
        OwnedDebugWatchExpression.AddHandler(KeyDownEvent, OnWatchExpressionKeyDown, RoutingStrategies.Tunnel);
        OwnedDebugWatches.AddHandler(KeyDownEvent, OnWatchGridKeyDown, RoutingStrategies.Tunnel);
    }

    private void OnShowLocalsClick(object? sender, RoutedEventArgs e)
    {
        if (_debuggerOwner is { } owner)
        {
            owner.IsWatchPaneOpen = false;
        }
    }

    private void OnShowWatchClick(object? sender, RoutedEventArgs e)
    {
        if (_debuggerOwner is { } owner)
        {
            owner.IsWatchPaneOpen = true;
            OwnedDebugWatchExpression.Focus(NavigationMethod.Tab);
        }
    }

    private void OnAddWatchClick(object? sender, RoutedEventArgs e) => _debuggerOwner?.AddWatch();
    private void OnPinWatchClick(object? sender, RoutedEventArgs e) => _debuggerOwner?.ToggleWatchPin();
    private void OnRemoveWatchClick(object? sender, RoutedEventArgs e) => _debuggerOwner?.RemoveSelectedWatch();

    private async void OnEvaluateWatchClick(object? sender, RoutedEventArgs e)
    {
        if (_debuggerOwner is { } owner)
        {
            await owner.EvaluateWatchAsync();
        }
    }

    private void OnWatchExpressionKeyDown(object? sender, KeyEventArgs e)
    {
        if (e is { Key: Key.Enter, KeyModifiers: KeyModifiers.None })
        {
            e.Handled = true;
            _debuggerOwner?.AddWatch();
        }
    }

    private async void OnWatchGridKeyDown(object? sender, KeyEventArgs e)
    {
        if (_debuggerOwner is not { IsWatchPaneOpen: true, SelectedWatch: { } row } owner ||
            !ReferenceEquals(row, OwnedDebugWatches.SelectedItem))
        {
            return;
        }

        if (e is { Key: Key.Delete, KeyModifiers: KeyModifiers.None })
        {
            e.Handled = true;
            owner.RemoveSelectedWatch();
        }
        else if (e.Key == Key.C && e.KeyModifiers is KeyModifiers.Control or KeyModifiers.Meta && Clipboard is { } clipboard)
        {
            e.Handled = true;
            await clipboard.SetTextAsync(row.Value);
        }
    }
}
