using System.Collections.ObjectModel;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    internal const string ExplorerEntryHiddenMessage = "This path is hidden by Explorer View Options. Show all entries to reveal it.";
    private readonly ExplorerDirectoryItems _explorerRootItems = new();
    private ExplorerVisibility _explorerVisibility;
    private long _explorerVisibilityRevision;

    public ObservableCollection<FileExplorerItemViewModel> FileExplorerItems => _explorerRootItems;
    public ReadOnlyObservableCollection<FileExplorerItemViewModel> VisibleFileExplorerItems => _explorerRootItems.Visible;
    public bool IsExplorerFiltered => _explorerVisibility != ExplorerVisibility.All;

    public bool HideExplorerHiddenItems
    {
        get => _explorerVisibility.HasFlag(ExplorerVisibility.HideHidden);
        set => SetExplorerVisibilityFlag(ExplorerVisibility.HideHidden, value);
    }

    public bool HideExplorerBuildFolders
    {
        get => _explorerVisibility.HasFlag(ExplorerVisibility.HideBuild);
        set => SetExplorerVisibilityFlag(ExplorerVisibility.HideBuild, value);
    }

    internal void ShowAllExplorerItems() => SetExplorerVisibility(ExplorerVisibility.All);

    private void SetExplorerVisibilityFlag(ExplorerVisibility flag, bool enabled) =>
        SetExplorerVisibility(enabled ? _explorerVisibility | flag : _explorerVisibility & ~flag);

    private void SetExplorerVisibility(ExplorerVisibility next)
    {
        if (_explorerVisibility == next) return;
        _explorerVisibility = next;
        _explorerVisibilityRevision++;
        _fileExplorerRevealRevision++;
        InvalidatePendingExplorerFollow();
        CancelExplorerBatchOpen();

        var selection = SelectedFileExplorerItem;
        if (selection is not null) SetFileExplorerSelection(selection);
        _explorerRootItems.SetFilter(next);
        foreach (var item in EnumerateFileExplorerItems(FileExplorerItems))
            if (item.IsDirectory) item.DirectoryItems.SetFilter(next);

        OnPropertyChanged(nameof(HideExplorerHiddenItems));
        OnPropertyChanged(nameof(HideExplorerBuildFolders));
        OnPropertyChanged(nameof(IsExplorerFiltered));
    }

    private bool ExplorerFilterShows(FileExplorerItemViewModel item) => ExplorerDirectoryItems.Shows(item, _explorerVisibility);

    private FileExplorerItemViewModel? GetShownExplorerSelection(FileExplorerItemViewModel item)
    {
        if (!IsExplorerFiltered) return item;
        if (GetWorkspaceFileSegments(WorkspaceFolderPath, item.FullPath) is not { } route) return null;
        FileExplorerItemViewModel? shown = null;
        IEnumerable<FileExplorerItemViewModel> siblings = FileExplorerItems;
        var path = WorkspaceFolderPath;
        foreach (var segment in route)
        {
            path = Path.Combine(path, segment);
            var child = siblings.FirstOrDefault(candidate => !candidate.IsPlaceholder && PathsEqual(candidate.FullPath, path));
            if (child is null || !ExplorerFilterShows(child)) return shown;
            shown = child;
            if (!child.IsDirectory) break;
            siblings = child.Children;
        }
        return shown;
    }
}
