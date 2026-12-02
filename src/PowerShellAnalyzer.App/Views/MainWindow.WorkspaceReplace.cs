using Avalonia.Interactivity;
using Avalonia.Threading;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class MainWindow
{
    private WorkspaceReplaceWindow? _workspaceReplacement;

    private async void OnReplaceInFilesClick(object? sender, RoutedEventArgs e) => await ShowWorkspaceReplacementAsync();

    private async Task ShowWorkspaceReplacementAsync()
    {
        if (_workspaceReplacement is { } existing)
        {
            existing.Activate();
            return;
        }
        if (!IsVisible || DataContext is not MainWindowViewModel workspace) return;

        WorkspaceReplaceWindow? dialog = null;
        if (workspace.CreateWorkspaceReplacement(() => dialog is not null && ReferenceEquals(_workspaceReplacement, dialog) &&
            IsVisible && ReferenceEquals(DataContext, workspace)) is not { } model) return;
        dialog = new WorkspaceReplaceWindow { DataContext = model };
        _workspaceReplacement = dialog;
        try
        {
            if (await dialog.ShowDialog<bool>(this) && IsVisible && ReferenceEquals(DataContext, workspace))
                Dispatcher.UIThread.Post(() =>
                {
                    if (IsVisible && ReferenceEquals(DataContext, workspace)) DocumentArea.FocusActiveEditor();
                }, DispatcherPriority.Loaded);
        }
        finally
        {
            if (ReferenceEquals(_workspaceReplacement, dialog)) _workspaceReplacement = null;
        }
    }

    private void OnUndoWorkspaceReplaceClick(object? sender, RoutedEventArgs e) => (DataContext as MainWindowViewModel)?.UndoWorkspaceReplacement();

    private void CloseWorkspaceReplacement()
    {
        var dialog = _workspaceReplacement;
        _workspaceReplacement = null;
        dialog?.Close(false);
    }
}
