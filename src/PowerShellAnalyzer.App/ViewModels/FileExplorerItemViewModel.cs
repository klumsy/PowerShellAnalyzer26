using System.Collections.ObjectModel;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed class FileExplorerItemViewModel : ViewModelBase
{
    internal const string LoadingLabel = "Loading folder...";
    internal const string LoadFailedLabel = "Could not load folder";
    private readonly string _extension;

    public FileExplorerItemViewModel(string name, string fullPath, bool isDirectory, bool hasChildren)
    {
        Name = name;
        FullPath = fullPath;
        IsDirectory = isDirectory;
        _extension = isDirectory ? string.Empty : Path.GetExtension(name).ToLowerInvariant();
        HasChildren = hasChildren;

        if (isDirectory && hasChildren)
        {
            Children.Add(CreatePlaceholder(LoadingLabel));
        }

        _loadState = isDirectory
            ? hasChildren ? FileExplorerLoadState.NotLoaded : FileExplorerLoadState.Empty
            : FileExplorerLoadState.Loaded;
    }

    public string Name { get; }

    public string FullPath { get; }

    public bool IsDirectory { get; }

    public bool IsScript => _extension == ".ps1";
    public bool IsModule => _extension == ".psm1";
    public bool IsPowerShellData => _extension == ".psd1";
    public bool IsStructuredData => _extension is ".json" or ".jsonc" or ".xml" or ".yaml" or ".yml" or ".csv" or ".toml";
    public bool IsDocumentation => _extension is ".md" or ".rst" or ".txt";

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
