using Avalonia.Controls;
using Avalonia.Platform.Storage;

namespace PowerShellAnalyzer.App.Views;

public interface IWorkspacePathPicker
{
    Task<string?> PickFolderAsync(Window owner);
    Task<string?> PickMoveFolderAsync(Window owner, string workspaceRoot) => PickFolderAsync(owner);
    Task<string?> PickFileAsync(Window owner);
    Task<string?> PickSavePathAsync(Window owner, string suggestedName);
    Task<string?> PickResultsExportPathAsync(Window owner, string suggestedName) => Task.FromResult<string?>(null);
}

internal sealed class WorkspacePathPicker : IWorkspacePathPicker
{
    public async Task<string?> PickMoveFolderAsync(Window owner, string workspaceRoot)
    {
        using var root = await owner.StorageProvider.TryGetFolderFromPathAsync(workspaceRoot);
        var items = await owner.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Move to Folder in Workspace",
            SuggestedStartLocation = root,
            AllowMultiple = false
        });
        return GetLocalPath(items.FirstOrDefault());
    }

    public async Task<string?> PickFolderAsync(Window owner)
    {
        var items = await owner.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Open Folder",
            AllowMultiple = false
        });
        return GetLocalPath(items.FirstOrDefault());
    }

    public async Task<string?> PickFileAsync(Window owner)
    {
        var items = await owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Open File",
            AllowMultiple = false
        });
        return GetLocalPath(items.FirstOrDefault());
    }

    public async Task<string?> PickSavePathAsync(Window owner, string suggestedName)
    {
        var item = await owner.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Save Script As",
            SuggestedFileName = suggestedName
        });
        return GetLocalPath(item);
    }

    public async Task<string?> PickResultsExportPathAsync(Window owner, string suggestedName)
    {
        var csv = new FilePickerFileType("CSV data") { Patterns = ["*.csv"], MimeTypes = ["text/csv"] };
        var item = await owner.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Export Grouped Results as CSV",
            SuggestedFileName = suggestedName,
            DefaultExtension = "csv",
            FileTypeChoices = [csv],
            ShowOverwritePrompt = false
        });
        return GetLocalPath(item);
    }

    private static string? GetLocalPath(IStorageItem? item) => item is null
        ? null
        : item.TryGetLocalPath() ?? throw new NotSupportedException("Choose a path on the local file system.");
}
