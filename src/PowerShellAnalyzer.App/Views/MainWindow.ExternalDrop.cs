using System.Runtime.InteropServices;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using AvaloniaEdit.Editing;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.Views;

public partial class MainWindow
{
    private CancellationTokenSource? _externalDrop;
    private bool _editorExternalDropActive;
    private string? _editorExplorerDropName;

    static MainWindow()
    {
        // Class handlers run before AvaloniaEdit's instance handlers. File payloads
        // often also contain text; that text must not be inserted into the script.
        DragDrop.DragEnterEvent.AddClassHandler<TextArea>(KeepExternalFilesOutOfEditorText);
        DragDrop.DragOverEvent.AddClassHandler<TextArea>(KeepExternalFilesOutOfEditorText);
        DragDrop.DragLeaveEvent.AddClassHandler<TextArea>(KeepExternalFilesOutOfEditorText);
        DragDrop.DropEvent.AddClassHandler<TextArea>(KeepExternalFilesOutOfEditorText);
    }

    private static void KeepExternalFilesOutOfEditorText(TextArea area, DragEventArgs e)
    {
        if (e.DataTransfer.Contains(DataFormat.File) && TopLevel.GetTopLevel(area) is MainWindow workbench &&
            workbench.DocumentArea.IsVisualAncestorOf(area))
            e.Handled = true;
    }

    private void ConfigureExternalWorkspaceDrop()
    {
        Configure(WorkbenchSidebar, visible => ExplorerExternalDropHint.IsVisible = visible);
        Configure(DocumentArea, SetExternalEditorDropHint);

        void Configure(Control target, Action<bool> setHint)
        {
            DragDrop.SetAllowDrop(target, true);
            target.AddHandler(DragDrop.DragEnterEvent, ShowHint, RoutingStrategies.Bubble, handledEventsToo: true);
            target.AddHandler(DragDrop.DragOverEvent, ShowHint, RoutingStrategies.Bubble, handledEventsToo: true);
            target.AddHandler(DragDrop.DragLeaveEvent, (_, _) => setHint(false), RoutingStrategies.Bubble, handledEventsToo: true);
            target.AddHandler(DragDrop.DropEvent, OnExternalWorkspaceDrop, RoutingStrategies.Bubble, handledEventsToo: true);

            void ShowHint(object? sender, DragEventArgs e)
            {
                if (!e.DataTransfer.Contains(DataFormat.File))
                {
                    if (!e.Handled) e.DragEffects = DragDropEffects.None;
                    return;
                }
                e.Handled = true;
                e.DragEffects = target.IsEffectivelyVisible && DataContext is MainWindowViewModel { CanOpenExternalDrop: true } && IsVisible
                    ? e.DragEffects & DragDropEffects.Copy : DragDropEffects.None;
                setHint(e.DragEffects == DragDropEffects.Copy);
            }
        }
    }

    private async void OnExternalWorkspaceDrop(object? sender, DragEventArgs e)
    {
        ClearExternalDropHints();
        if (!e.DataTransfer.Contains(DataFormat.File))
        {
            if (!e.Handled) e.DragEffects = DragDropEffects.None;
            return;
        }
        e.Handled = true;
        var allowsCopy = (e.DragEffects & DragDropEffects.Copy) != 0;
        e.DragEffects = DragDropEffects.None;
        if (!allowsCopy || !IsVisible || sender is not Control { IsEffectivelyVisible: true } ||
            DataContext is not MainWindowViewModel { CanOpenExternalDrop: true } owner)
            return;

        List<DroppedWorkspaceItem> entries = [];
        try
        {
            // Copy only local paths and kinds while the platform drag payload is alive.
            foreach (var item in e.DataTransfer.Items)
            {
                if (!item.Formats.Contains(DataFormat.File)) continue;
                if (entries.Count == MainWindowViewModel.DropItemLimit)
                {
                    owner.StatusText = $"Drop up to {MainWindowViewModel.DropItemLimit} local files and folders at a time.";
                    return;
                }
                var file = item.TryGetFile();
                if (file is not (IStorageFile or IStorageFolder) || file.TryGetLocalPath() is not { } path)
                {
                    owner.StatusText = "Drop files or folders stored on the local file system.";
                    return;
                }
                entries.Add(new(path, file is IStorageFolder));
            }
        }
        catch (Exception error) when (error is ArgumentException or IOException or UnauthorizedAccessException or NotSupportedException or COMException)
        {
            owner.StatusText = $"Could not read the dropped paths: {error.Message}";
            return;
        }

        if (entries.Count == 0) return;
        e.DragEffects = DragDropEffects.Copy;
        _externalDrop?.Cancel();
        using var request = new CancellationTokenSource();
        _externalDrop = request;
        try { await owner.OpenDroppedWorkspaceItemsAsync(entries, request.Token); }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        finally
        {
            if (ReferenceEquals(_externalDrop, request)) _externalDrop = null;
        }
    }

    private void ClearExternalDropHints()
    {
        ExplorerExternalDropHint.IsVisible = false;
        SetExternalEditorDropHint(false);
    }

    internal void SetExplorerEditorDropHint(string? fileName)
    {
        _editorExplorerDropName = fileName;
        UpdateEditorDropHint();
    }

    private void SetExternalEditorDropHint(bool visible)
    {
        _editorExternalDropActive = visible;
        UpdateEditorDropHint();
    }

    private void UpdateEditorDropHint()
    {
        EditorDropDetail.Text = _editorExplorerDropName ?? "Files or one workspace folder";
        EditorExternalDropHint.IsVisible = _editorExplorerDropName is not null || _editorExternalDropActive;
    }

    private void CancelExternalWorkspaceDrop()
    {
        ClearExternalDropHints();
        var old = _externalDrop;
        _externalDrop = null;
        old?.Cancel();
    }
}
