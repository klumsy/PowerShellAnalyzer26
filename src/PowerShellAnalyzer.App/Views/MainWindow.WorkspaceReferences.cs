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

        await ShowReferenceLookupAsync(owner, new(search.Build, search.Open));
    }

    internal async Task ShowExplorerFileReferencesAsync(FileExplorerItemViewModel item)
    {
        if (!IsVisible || _isWorkspacePickerOpen || DataContext is not MainWindowViewModel owner) return;
        if (_workspaceReferencesWindow is { } active)
        {
            active.Activate();
            return;
        }
        if (owner.CreateExplorerFileReferenceLookup(item) is { } lookup)
            await ShowReferenceLookupAsync(owner, lookup);
    }

    private async Task ShowReferenceLookupAsync(MainWindowViewModel owner, MainWindowViewModel.ReferenceLookup lookup)
    {
        var focusOrigin = FocusManager?.GetFocusedElement();
        var window = new WorkspaceReferencesWindow { Search = lookup };
        _workspaceReferencesWindow = window;
        var jump = await ShowKeyboardDialogAsync<WorkspaceReferencesWindow.ReferenceJump?>(window);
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

    private Task<TResult> ShowKeyboardDialogAsync<TResult>(Window dialog)
    {
        var result = dialog.ShowDialog<TResult>(this);
        if (dialog.TryGetPlatformHandle() is { HandleDescriptor: "XID" })
        {
            // X11 can map the dialog without taking focus from the owner. Give the
            // window manager one chance to finish mapping, then retry only in this app.
            DispatcherTimer.RunOnce(() =>
            {
                if (IsVisible && IsActive && dialog.IsVisible && !dialog.IsActive && OwnedWindows.Contains(dialog))
                    dialog.Activate();
            }, TimeSpan.FromMilliseconds(80));
        }
        return result;
    }

    private void CloseWorkspaceReferences()
    {
        CloseWorkspaceCallHierarchy();
        var window = _workspaceReferencesWindow;
        _workspaceReferencesWindow = null;
        window?.Close();
    }
}
