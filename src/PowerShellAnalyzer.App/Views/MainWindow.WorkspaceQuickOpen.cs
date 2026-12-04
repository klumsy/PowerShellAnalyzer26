using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class MainWindow
{
    private WorkspaceQuickOpenWindow? _workspaceQuickOpenWindow;

    private async void OnWorkspaceQuickOpenClick(object? sender, RoutedEventArgs e) => await ShowWorkspaceQuickOpenAsync();

    private async Task ShowWorkspaceQuickOpenAsync()
    {
        if (DataContext is not MainWindowViewModel viewModel || !IsVisible || _isWorkspacePickerOpen)
        {
            return;
        }

        if (!viewModel.CanOpenWorkspaceQuickOpen)
        {
            viewModel.StatusText = "Open a workspace folder to use Quick Open.";
            return;
        }

        if (_workspaceQuickOpenWindow is { } existing)
        {
            existing.Activate();
            return;
        }

        var origin = FocusManager?.GetFocusedElement();
        var quickOpen = viewModel.CreateWorkspaceQuickOpen();
        var window = new WorkspaceQuickOpenWindow { DataContext = quickOpen };
        _workspaceQuickOpenWindow = window;
        var opened = await window.ShowDialog<bool>(this);
        if (!ReferenceEquals(_workspaceQuickOpenWindow, window))
        {
            return;
        }

        _workspaceQuickOpenWindow = null;
        Dispatcher.UIThread.Post(() =>
        {
            if (_workspaceQuickOpenWindow is not null || !IsVisible || !ReferenceEquals(DataContext, viewModel) || !quickOpen.IsCurrent)
            {
                return;
            }

            if (opened && quickOpen.CompletedAction == WorkspaceQuickOpenAction.Reveal)
            {
                if (viewModel.SelectedFileExplorerItem is { } item && string.Equals(item.FullPath, quickOpen.CompletedPath,
                    OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
                {
                    WorkbenchSidebar.FocusRevealedExplorerRow(viewModel, item);
                }
                return;
            }

            if (opened && quickOpen.CompletedNavigation is { } target)
            {
                DocumentArea.RevealSourceLocation(target.Document, target.Offset, () => _workspaceQuickOpenWindow is null &&
                    IsVisible && ReferenceEquals(DataContext, viewModel) && quickOpen.IsCurrent && target.IsCurrent(viewModel));
                return;
            }

            if (opened || origin is not Control { IsEffectivelyVisible: true } control || GetTopLevel(control) != this || !control.Focus())
            {
                DocumentArea.FocusActiveEditor();
            }
        }, DispatcherPriority.Loaded);
    }

    private void CloseWorkspaceQuickOpen()
    {
        var window = _workspaceQuickOpenWindow;
        _workspaceQuickOpenWindow = null;
        window?.Close();
    }
}
