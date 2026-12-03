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
    private long _explorerClipboardPublication;

    internal void InvalidateExplorerClipboardExport() => _explorerClipboardPublication++;

    internal async Task PublishExplorerFilesAsync(MainWindowViewModel owner, ExplorerClipboardExport export)
    {
        if (Clipboard is not { } clipboard || !export.IsCurrent() || !ReferenceEquals(DataContext, owner)) return;
        var request = ++_explorerClipboardPublication;
        var resolved = new List<IStorageItem>(export.Items.Count);
        var published = false;
        try
        {
            await export.VerifyPathsAsync();
            if (!IsCurrent()) return;
            foreach (var entry in export.Items)
            {
                var item = entry.IsDirectory
                    ? (IStorageItem?)await StorageProvider.TryGetFolderFromPathAsync(entry.Path)
                    : await StorageProvider.TryGetFileFromPathAsync(entry.Path);
                if (item is not null) resolved.Add(item);
                if (!IsCurrent()) return;
                if (item?.TryGetLocalPath() is not { } path || !string.Equals(
                    Path.TrimEndingDirectorySeparator(path), Path.TrimEndingDirectorySeparator(entry.Path),
                    OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
                    throw new IOException($"The desktop could not resolve {Path.GetFileName(entry.Path)} as the same local item.");
            }
            if (!IsCurrent()) return;
            await clipboard.SetFilesAsync(resolved);
            published = true;
            await clipboard.FlushAsync();
            if (IsCurrent()) owner.StatusText = $"Copied {resolved.Count} item{(resolved.Count == 1 ? "" : "s")} to the system clipboard.";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or
            InvalidOperationException or NotSupportedException or COMException)
        {
            if (IsCurrent()) owner.StatusText = published
                ? $"Files copied, but the system could not retain them after exit: {error.Message}"
                : $"Could not copy clipboard files: {error.Message}";
        }
        finally
        {
            // Once published, the platform may ask for the storage items later.
            if (!published)
                foreach (var item in resolved) item.Dispose();
        }

        bool IsCurrent() => IsVisible && request == _explorerClipboardPublication &&
            ReferenceEquals(DataContext, owner) && export.IsCurrent();
    }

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
