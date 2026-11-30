using System.Collections.ObjectModel;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed class PropertyNodeViewModel : ViewModelBase
{
    private readonly Action<bool>? _expansionChanged;
    private bool _isExpanded;

    public PropertyNodeViewModel(string name, string typeName, string displayValue, string? capturedPath,
        IReadOnlyList<PropertyNodeViewModel> children, string treePreview, bool isExpanded, Action<bool>? expansionChanged)
    {
        Name = name;
        TypeName = typeName;
        DisplayValue = displayValue;
        CapturedPath = capturedPath;
        TreePreview = treePreview;
        _isExpanded = isExpanded;
        _expansionChanged = expansionChanged;

        foreach (var child in children)
        {
            Children.Add(child);
        }
    }

    public string Name { get; }

    public string TypeName { get; }

    public string DisplayValue { get; }

    public string TreePreview { get; }

    public string TreePreviewTip => string.IsNullOrEmpty(TypeName) ? DisplayValue : $"{DisplayValue}\n{TypeName}";

    public string? CapturedPath { get; }

    public bool IsExpanded
    {
        get => _isExpanded;
        set
        {
            if (SetProperty(ref _isExpanded, value))
            {
                _expansionChanged?.Invoke(value);
            }
        }
    }

    public ObservableCollection<PropertyNodeViewModel> Children { get; } = [];
}
