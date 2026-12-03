using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class MainWindow
{
    private WorkspaceReferencesWindow? _workspaceReferencesWindow;

    private async void OnFindReferencesClick(object? sender, RoutedEventArgs e) => await ShowWorkspaceReferencesAsync();

    internal async Task ShowWorkspaceReferencesAsync(int? targetOffset = null, bool parameterOnly = false)
    {
        if (!IsVisible || DataContext is not MainWindowViewModel owner || _isWorkspacePickerOpen)
            return;
        if (_workspaceReferencesWindow is { } active)
        {
            active.Activate();
            return;
        }
        if (DocumentArea.GetActiveEditorHelpSource() is not { } editor ||
            owner.CreateWorkspaceReferenceSearch(targetOffset ?? editor.CaretOffset, allowSourceVariable: !parameterOnly,
                parameterOnly: parameterOnly) is not { } search)
        {
            owner.StatusText = parameterOnly ? "Find Parameter Call Sites needs an open script and an idle runspace."
                : "Find References needs an open PowerShell script.";
            return;
        }

        var focusOrigin = FocusManager?.GetFocusedElement();
        var window = new WorkspaceReferencesWindow { Search = search };
        _workspaceReferencesWindow = window;
        var jump = await window.ShowDialog<WorkspaceReferencesWindow.ReferenceJump?>(this);
        if (!ReferenceEquals(_workspaceReferencesWindow, window))
            return;
        _workspaceReferencesWindow = null;
        Dispatcher.UIThread.Post(() =>
        {
            if (_workspaceReferencesWindow is not null || !IsVisible || !ReferenceEquals(owner, DataContext))
                return;
            if (jump is { } result && result.Target.IsCurrent(owner))
                DocumentArea.FocusActiveSearchMatch(result.Target.Document, result.Target.Offset, result.Length);
            else if (focusOrigin is not Control { IsEffectivelyVisible: true } control ||
                     GetTopLevel(control) != this || !control.Focus())
                DocumentArea.FocusActiveEditor();
        }, DispatcherPriority.Loaded);
    }

    private void CloseWorkspaceReferences()
    {
        CloseWorkspaceCallHierarchy();
        var window = _workspaceReferencesWindow;
        _workspaceReferencesWindow = null;
        window?.Close();
    }
}
