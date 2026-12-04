using System.Collections.ObjectModel;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed class FileExplorerItemViewModel : ViewModelBase
{
    internal const string LoadingLabel = "Loading folder...";
    internal const string LoadFailedLabel = "Could not load folder";
    private readonly string _extension;
    private ExplorerDirectoryItems? _directoryItems;
    internal ExplorerDirectoryItems DirectoryItems => _directoryItems ??= new();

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

    internal bool HiddenAttribute { get; set; }
    internal bool IsHidden => IsHiddenEntry(Name, IsDirectory, HiddenAttribute);
    internal bool IsBuildFolder => IsBuildFolderEntry(Name, IsDirectory);

    internal static bool IsHiddenEntry(string name, bool isDirectory, bool hiddenAttribute) => hiddenAttribute || name.StartsWith('.') ||
        !isDirectory && (name.Equals("Thumbs.db", StringComparison.OrdinalIgnoreCase) ||
                         name.Equals("Desktop.ini", StringComparison.OrdinalIgnoreCase));
    internal static bool IsBuildFolderEntry(string name, bool isDirectory) => isDirectory && (name.Equals("bin", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("obj", StringComparison.OrdinalIgnoreCase) || name.Equals("TestResults", StringComparison.OrdinalIgnoreCase));

    public bool IsScript => _extension == ".ps1";
    public bool IsModule => _extension == ".psm1";
    public bool IsPowerShellData => _extension == ".psd1";
    public bool IsStructuredData => _extension is ".json" or ".jsonc" or ".xml" or ".yaml" or ".yml" or ".csv" or ".toml";
    public bool IsDocumentation => _extension is ".md" or ".rst" or ".txt";
    internal bool CanCheckSyntax => !IsPlaceholder && (IsDirectory || IsScript || IsModule || IsPowerShellData);

    private int _parseIssueCount;
    public int ParseIssueCount
    {
        get => _parseIssueCount;
        internal set
        {
            if (!SetProperty(ref _parseIssueCount, value)) return;
            OnPropertyChanged(nameof(HasParseIssues));
            OnPropertyChanged(nameof(ParseIssueBadge));
            OnPropertyChanged(nameof(ParseIssueDescription));
        }
    }

    public bool HasParseIssues => ParseIssueCount > 0;
    public string ParseIssueBadge => ParseIssueCount > 99 ? "99+" : ParseIssueCount.ToString(System.Globalization.CultureInfo.CurrentCulture);
    public string ParseIssueDescription => $"{ParseIssueCount:N0} current parse {(ParseIssueCount == 1 ? "issue" : "issues")} " +
        (IsDirectory ? "in open files in this folder" : "in the open file");

    private string _gitBadge = "";
    private string _gitDescription = "";
    public string GitBadge => _gitBadge;
    public string GitDescription => _gitDescription;
    public bool HasGitBadge => GitBadge.Length != 0;
    public bool GitHasConflict => GitBadge == "!";
    public bool GitIsModified => GitBadge is "M" or "T";
    public bool GitIsNew => GitBadge is "A" or "U";

    internal void SetGitDecoration(string badge, string description)
    {
        if (SetProperty(ref _gitBadge, badge, nameof(GitBadge)))
        {
            OnPropertyChanged(nameof(HasGitBadge));
            OnPropertyChanged(nameof(GitHasConflict));
            OnPropertyChanged(nameof(GitIsModified));
            OnPropertyChanged(nameof(GitIsNew));
        }
        SetProperty(ref _gitDescription, description, nameof(GitDescription));
    }

    private bool _hasChildren;

    public bool HasChildren
    {
        get => _hasChildren;
        internal set => SetProperty(ref _hasChildren, value);
    }

    public ObservableCollection<FileExplorerItemViewModel> Children => DirectoryItems;
    public IReadOnlyList<FileExplorerItemViewModel> VisibleChildren => IsDirectory ? DirectoryItems.Visible : [];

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
