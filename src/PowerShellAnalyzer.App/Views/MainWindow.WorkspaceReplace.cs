using Avalonia.Interactivity;
using Avalonia.Threading;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class MainWindow
{
    private WorkspaceReplaceWindow? _workspaceReplacement;

    private async void OnReplaceInFilesClick(object? sender, RoutedEventArgs e) => await ShowWorkspaceReplacementAsync();
    private async void OnRenameWorkspaceSymbolClick(object? sender, RoutedEventArgs e) =>
        await ShowWorkspaceReplacementAsync(WorkspaceEditMode.RenameSymbol);
    private async void OnRenameLocalVariableClick(object? sender, RoutedEventArgs e) =>
        await ShowWorkspaceReplacementAsync(WorkspaceEditMode.RenameLocalVariable);

    internal Task ShowLocalVariableRenameAsync(int caret) =>
        ShowWorkspaceReplacementAsync(WorkspaceEditMode.RenameLocalVariable, caret);

    internal Task ShowWorkspaceSymbolRenameAsync(int caret) =>
        ShowWorkspaceReplacementAsync(WorkspaceEditMode.RenameSymbol, caret);

    private async Task ShowWorkspaceReplacementAsync(WorkspaceEditMode mode = WorkspaceEditMode.ReplaceInFiles,
        int? targetCaret = null, WorkspaceReplaceSeed? seed = null)
    {
        if (_workspaceReplacement is { } existing)
        {
            existing.Activate();
            return;
        }
        if (!IsVisible || DataContext is not MainWindowViewModel workspace) return;

        WorkspaceReplaceWindow? dialog = null;
        bool IsDialogCurrent() => dialog is not null && ReferenceEquals(_workspaceReplacement, dialog) &&
            IsVisible && ReferenceEquals(DataContext, workspace);
        var caret = targetCaret ?? DocumentArea.GetActiveEditorHelpSource()?.CaretOffset;
        var model = mode switch
        {
            WorkspaceEditMode.RenameLocalVariable when caret is { } offset => workspace.CreateLocalVariableRename(offset,
                IsDialogCurrent, (draft, change) => DocumentArea.GetActiveEditorView()?.ApplyLocalVariableRename(draft, change) == true),
            WorkspaceEditMode.RenameSymbol when caret is { } offset => workspace.CreateWorkspaceReferenceSearch(offset)?.CreateRename?.Invoke(IsDialogCurrent),
            WorkspaceEditMode.ReplaceInFiles => workspace.CreateWorkspaceReplacement(IsDialogCurrent),
            _ => null
        };
        if (model is null)
        {
            if (mode == WorkspaceEditMode.RenameSymbol)
                workspace.StatusText = "Rename Symbol needs an open workspace and an idle runspace.";
            else if (mode == WorkspaceEditMode.RenameLocalVariable)
                workspace.StatusText = "Put the caret on a PowerShell variable in the current editor.";
            return;
        }
        if (seed is not null)
        {
            model.Query = seed.Query;
            model.MatchCase = seed.MatchCase;
            model.FilePatterns = seed.FilePatterns;
            model.UseRegex = seed.UseRegex;
        }
        dialog = new WorkspaceReplaceWindow { DataContext = model };
        _workspaceReplacement = dialog;
        try
        {
            if (await ShowKeyboardDialogAsync<bool>(dialog) && IsVisible && ReferenceEquals(DataContext, workspace))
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
