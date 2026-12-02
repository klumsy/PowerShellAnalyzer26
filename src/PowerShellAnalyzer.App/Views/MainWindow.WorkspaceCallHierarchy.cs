using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class MainWindow
{
    private WorkspaceCallHierarchyWindow? _workspaceCallHierarchyWindow;

    private async void OnWorkspaceCallHierarchyClick(object? sender, RoutedEventArgs e)
    {
        if (!IsVisible || DataContext is not MainWindowViewModel owner || _isWorkspacePickerOpen) return;
        if (_workspaceCallHierarchyWindow is { } active)
        {
            active.Activate();
            return;
        }
        if (DocumentArea.GetActiveEditorHelpSource() is not { } editor ||
            owner.CreateWorkspaceReferenceSearch(editor.CaretOffset) is not { } search)
        {
            owner.StatusText = "Call Hierarchy needs an open script and an idle runspace.";
            return;
        }

        var focusOrigin = FocusManager?.GetFocusedElement();
        var window = new WorkspaceCallHierarchyWindow { Search = search };
        _workspaceCallHierarchyWindow = window;
        var jump = await window.ShowDialog<WorkspaceReferencesWindow.ReferenceJump?>(this);
        if (!ReferenceEquals(window, _workspaceCallHierarchyWindow)) return;
        _workspaceCallHierarchyWindow = null;
        Dispatcher.UIThread.Post(() =>
        {
            if (_workspaceCallHierarchyWindow is not null || !IsVisible || !ReferenceEquals(owner, DataContext))
                return;
            if (jump is { } result && result.Target.IsCurrent(owner))
                DocumentArea.FocusActiveSearchMatch(result.Target.Document, result.Target.Offset, result.Length);
            else if (focusOrigin is not Control { IsEffectivelyVisible: true } control ||
                     GetTopLevel(control) != this || !control.Focus())
                DocumentArea.FocusActiveEditor();
        }, DispatcherPriority.Loaded);
    }

    private void CloseWorkspaceCallHierarchy()
    {
        var window = _workspaceCallHierarchyWindow;
        _workspaceCallHierarchyWindow = null;
        window?.Close();
    }
}
