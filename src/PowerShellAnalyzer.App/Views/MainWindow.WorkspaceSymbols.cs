using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class MainWindow
{
    private WorkspaceSymbolsWindow? _workspaceSymbolsWindow;

    private async void OnWorkspaceSymbolsClick(object? sender, RoutedEventArgs e) => await ShowWorkspaceSymbolsAsync();

    private async Task ShowWorkspaceSymbolsAsync()
    {
        if (!IsVisible || DataContext is not MainWindowViewModel owner || _isWorkspacePickerOpen)
            return;
        if (_workspaceSymbolsWindow is { } active)
        {
            active.Activate();
            return;
        }

        var focusOrigin = FocusManager?.GetFocusedElement();
        using var model = owner.CreateWorkspaceSymbols();
        var window = new WorkspaceSymbolsWindow { DataContext = model };
        _workspaceSymbolsWindow = window;
        var target = await window.ShowDialog<WorkspaceSymbolNavigation?>(this);
        if (!ReferenceEquals(_workspaceSymbolsWindow, window))
            return;
        _workspaceSymbolsWindow = null;

        bool IsCurrent() => _workspaceSymbolsWindow is null && IsVisible && ReferenceEquals(owner, DataContext);
        if (target is not null)
            DocumentArea.RevealSourceLocation(target.Document, target.Offset, () => IsCurrent() && target.IsCurrent(owner));
        else
            Dispatcher.UIThread.Post(() =>
            {
                if (IsCurrent() && (focusOrigin is not Control { IsEffectivelyVisible: true } control ||
                    GetTopLevel(control) != this || !control.Focus()))
                    DocumentArea.FocusActiveEditor();
            }, DispatcherPriority.Loaded);
    }

    private void CloseWorkspaceSymbols()
    {
        var window = _workspaceSymbolsWindow;
        _workspaceSymbolsWindow = null;
        window?.Close();
    }
}
