using System.Collections.ObjectModel;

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

        if (IsContainer && !IsPlaceholder)
        {
            Children.Add(CreatePlaceholder());
        }
    }

    public string Name { get; }

    public string DisplayPath { get; }

    public string ProviderName { get; }

    public bool IsContainer { get; }

    public string Root { get; }

    public string Description { get; }

    public bool IsPlaceholder { get; }

    public object? RawValue { get; }

    public string DisplayText => IsPlaceholder ? "Loading..." : $"{Name}  [{ProviderName}]";

    public string ItemKind => IsContainer ? "Container" : "Leaf";

    public bool CanOpenInEditor =>
        !IsPlaceholder &&
        !IsContainer &&
        string.Equals(ProviderName, "FileSystem", StringComparison.OrdinalIgnoreCase) &&
        File.Exists(DisplayPath);

    public ObservableCollection<ProviderItemViewModel> Children { get; } = [];

    public bool HasLoadedChildren { get; set; }

    private bool _isExpanded;

    public bool IsExpanded
    {
        get => _isExpanded;
        set => SetProperty(ref _isExpanded, value);
    }

    private static ProviderItemViewModel CreatePlaceholder() =>
        new("(loading)", string.Empty, string.Empty, false, null, null, isPlaceholder: true);
}
