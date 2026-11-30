using Avalonia.Controls;
using Avalonia.Platform.Storage;

namespace PowerShellAnalyzer.App.Views;

public interface IWorkspacePathPicker
{
    Task<string?> PickFolderAsync(Window owner);
    Task<string?> PickFileAsync(Window owner);
    Task<string?> PickSavePathAsync(Window owner, string suggestedName);
}

internal sealed class WorkspacePathPicker : IWorkspacePathPicker
{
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

    private static string? GetLocalPath(IStorageItem? item) => item is null
        ? null
        : item.TryGetLocalPath() ?? throw new NotSupportedException("Choose a path on the local file system.");
}
