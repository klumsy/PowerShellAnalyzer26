using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Globalization;
using System.Linq;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed class ProviderItemViewModel : ViewModelBase
{
    public ProviderItemViewModel(
        string name,
        string displayPath,
        string providerName,
        bool isContainer,
        string? root,
        string? description,
        object? rawValue = null,
        bool isPlaceholder = false)
    {
        Name = name;
        DisplayPath = displayPath;
        ProviderName = providerName;
        IsContainer = isContainer;
        Root = root ?? string.Empty;
        Description = description ?? string.Empty;
        RawValue = rawValue;
        IsPlaceholder = isPlaceholder;
        _loadState = isPlaceholder
            ? ProviderLoadState.Loaded
            : isContainer
                ? ProviderLoadState.NotLoaded
                : ProviderLoadState.Loaded;
        Children.CollectionChanged += OnChildrenChanged;

        if (IsContainer && !IsPlaceholder)
        {
            Children.Add(CreatePlaceholder());
        }
    }

    public string Name { get; }

    public string DisplayPath { get; }

    public string? LiteralProviderPath { get; init; }

    public string? LocationPath { get; init; }

    public string? ParentLocationPath { get; init; }

    public string ProviderName { get; }

    public bool IsContainer { get; }

    public string Root { get; }

    public string Description { get; }

    public bool IsPlaceholder { get; }

    public object? RawValue { get; }

    public long? SizeBytes { get; init; }

    public DateTime? LastModifiedUtc { get; init; }

    public string SizeDisplay => SizeBytes?.ToString("N0", CultureInfo.CurrentCulture) ?? string.Empty;

    public string LastModifiedDisplay => LastModifiedUtc?.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.CurrentCulture) ?? string.Empty;

    public string DisplayText => IsPlaceholder ? "Loading..." : $"{Name}  [{ProviderName}]";

    public string ItemKind => IsContainer ? "Container" : "Leaf";

    public bool CanOpenInEditor =>
        !IsPlaceholder &&
        !IsContainer &&
        string.Equals(ProviderName, "FileSystem", StringComparison.OrdinalIgnoreCase) &&
        Path.IsPathFullyQualified(DisplayPath);

    public ObservableCollection<ProviderItemViewModel> Children { get; } = [];

    private bool _hasLoadedChildren;

    public bool HasLoadedChildren
    {
        get => _hasLoadedChildren;
        set
        {
            if (SetProperty(ref _hasLoadedChildren, value))
            {
                OnPropertyChanged(nameof(HasChildren));
                OnPropertyChanged(nameof(LoadStateText));
            }
        }
    }

    public bool HasChildren =>
        !IsPlaceholder &&
        (!HasLoadedChildren
            ? IsContainer
            : Children.Any(static child => !child.IsPlaceholder));

    private ProviderLoadState _loadState;

    public ProviderLoadState LoadState
    {
        get => _loadState;
        set
        {
            if (SetProperty(ref _loadState, value))
            {
                OnPropertyChanged(nameof(IsLoading));
                OnPropertyChanged(nameof(HasError));
                OnPropertyChanged(nameof(LoadStateText));
                OnPropertyChanged(nameof(HasChildren));
            }
        }
    }

    public bool IsLoading => LoadState == ProviderLoadState.Loading;

    public bool HasError => LoadState == ProviderLoadState.Error;

    private string _loadErrorText = string.Empty;

    public string LoadErrorText
    {
        get => _loadErrorText;
        set
        {
            if (SetProperty(ref _loadErrorText, value))
            {
                OnPropertyChanged(nameof(HasError));
                OnPropertyChanged(nameof(LoadStateText));
            }
        }
    }

    public string LoadStateText =>
        !IsContainer ? "No children for this item." : LoadState switch
        {
            ProviderLoadState.Loading => "Loading children...",
            ProviderLoadState.Empty => "No children loaded.",
            ProviderLoadState.Error => string.IsNullOrWhiteSpace(LoadErrorText) ? "Failed to load children." : LoadErrorText,
            ProviderLoadState.Loaded when HasLoadedChildren => $"{Children.Count(static child => !child.IsPlaceholder)} children loaded.",
            _ => "Expand to load children."
        };

    private bool _isExpanded;

    public bool IsExpanded
    {
        get => _isExpanded;
        set => SetProperty(ref _isExpanded, value);
    }

    internal int LoadRequestVersion { get; set; }
    internal Task? ChildrenLoad { get; set; }

    private void OnChildrenChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        OnPropertyChanged(nameof(HasChildren));
        OnPropertyChanged(nameof(LoadStateText));
    }

    private static ProviderItemViewModel CreatePlaceholder() =>
        new("(loading)", string.Empty, string.Empty, false, null, null, isPlaceholder: true);
}
