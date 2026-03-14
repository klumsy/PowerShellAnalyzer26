using System.Collections.ObjectModel;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed class ProviderItemViewModel
{
    public ProviderItemViewModel(
        string name,
        string displayPath,
        string providerName,
        bool isContainer,
        string? description,
        object? rawValue = null,
        bool isPlaceholder = false)
    {
        Name = name;
        DisplayPath = displayPath;
        ProviderName = providerName;
        IsContainer = isContainer;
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

    public string Description { get; }

    public bool IsPlaceholder { get; }

    public object? RawValue { get; }

    public string DisplayText => IsPlaceholder ? "Loading..." : $"{Name}  [{ProviderName}]";

    public ObservableCollection<ProviderItemViewModel> Children { get; } = [];

    public bool HasLoadedChildren { get; set; }

    private static ProviderItemViewModel CreatePlaceholder() =>
        new("(loading)", string.Empty, string.Empty, false, null, null, isPlaceholder: true);
}
