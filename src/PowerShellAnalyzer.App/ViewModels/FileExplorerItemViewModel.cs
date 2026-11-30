using System.Collections.ObjectModel;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed class FileExplorerItemViewModel : ViewModelBase
{
    public FileExplorerItemViewModel(string name, string fullPath, bool isDirectory, bool hasChildren)
    {
        Name = name;
        FullPath = fullPath;
        IsDirectory = isDirectory;
        HasChildren = hasChildren;

        if (isDirectory && hasChildren)
        {
            Children.Add(CreatePlaceholder("<loading>"));
        }

        _loadState = isDirectory
            ? hasChildren ? FileExplorerLoadState.NotLoaded : FileExplorerLoadState.Empty
            : FileExplorerLoadState.Loaded;
    }

    public string Name { get; }

    public string FullPath { get; }

    public bool IsDirectory { get; }

    private bool _hasChildren;

    public bool HasChildren
    {
        get => _hasChildren;
        internal set => SetProperty(ref _hasChildren, value);
    }

    public ObservableCollection<FileExplorerItemViewModel> Children { get; } = [];

    internal Task? ChildrenLoadTask { get; set; }

    internal long ChildrenLoadRevision { get; set; }

    public bool IsPlaceholder { get; init; }

    public static FileExplorerItemViewModel CreatePlaceholder(string name)
    {
        return new FileExplorerItemViewModel(name, string.Empty, false, false) { IsPlaceholder = true };
    }

    private bool _childrenLoaded;

    public bool ChildrenLoaded
    {
        get => _childrenLoaded;
        set => SetProperty(ref _childrenLoaded, value);
    }

    private FileExplorerLoadState _loadState;

    public FileExplorerLoadState LoadState
    {
        get => _loadState;
        set => SetProperty(ref _loadState, value);
    }

    private string? _loadErrorText;

    public string? LoadErrorText
    {
        get => _loadErrorText;
        set => SetProperty(ref _loadErrorText, value);
    }

    private bool _isExpanded;

    public bool IsExpanded
    {
        get => _isExpanded;
        set => SetProperty(ref _isExpanded, value);
    }

    private bool _isDirty;

    public bool IsDirty
    {
        get => _isDirty;
        set
        {
            if (SetProperty(ref _isDirty, value))
            {
                OnPropertyChanged(nameof(DisplayName));
            }
        }
    }
    public string DisplayName => IsDirty ? $"{Name} *" : Name;
}
