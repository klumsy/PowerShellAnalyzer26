using System.Runtime.InteropServices;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.Views;

public partial class MainWindow
{
    private bool _reviewingClipboardImport;

    private async void OnPasteClipboardIntoWorkspace(object? sender, RoutedEventArgs e) =>
        await ShowExplorerClipboardImportAsync(null);

    internal async Task ShowExplorerClipboardImportAsync(FileExplorerItemViewModel? destination, Func<bool>? sourceIsCurrent = null)
    {
        if (_reviewingClipboardImport || !IsVisible || DataContext is not MainWindowViewModel owner || Clipboard is not { } clipboard)
            return;
        if (owner.CaptureExplorerClipboardImport(destination, IsCurrent) is not { } prepare)
        {
            owner.StatusText = "Open a folder and show Explorer to paste clipboard items into the workspace.";
            return;
        }

        _reviewingClipboardImport = true;
        try
        {
            var items = await ReadClipboardAsync(clipboard);
            if (!IsCurrent() || prepare(items) is not { } review) return;
            if (await new ExplorerClipboardWindow(review).ShowDialog<bool>(this) && IsCurrent() && owner.IsFileExplorerVisible)
                WorkbenchSidebar.FocusExplorer(owner);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or
            InvalidOperationException or NotSupportedException or COMException)
        {
            if (IsCurrent()) owner.StatusText = $"Could not read clipboard files: {error.Message}";
        }
        finally { _reviewingClipboardImport = false; }

        bool IsCurrent() => IsVisible && ReferenceEquals(DataContext, owner) && sourceIsCurrent?.Invoke() != false;
    }

    private static async Task<IReadOnlyList<DroppedWorkspaceItem>> ReadClipboardAsync(IClipboard clipboard)
    {
        using var data = await clipboard.TryGetDataAsync();
        if (data is null) return [];
        var local = new List<DroppedWorkspaceItem>();
        foreach (var entry in data.Items)
        {
            if (!entry.Formats.Contains(DataFormat.File)) continue;
            if (local.Count == MainWindowViewModel.ExplorerTransferLimit)
                throw new IOException($"Copy up to {MainWindowViewModel.ExplorerTransferLimit} local files and folders at a time.");
            using var item = await entry.TryGetFileAsync();
            if (item is not (IStorageFile or IStorageFolder) || item.TryGetLocalPath() is not { } path)
                throw new IOException("Copy files or folders stored on the local file system.");
            local.Add(new(path, item is IStorageFolder));
        }
        return local;
    }
}
