using System.Collections.ObjectModel;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed class PropertyNodeViewModel
{
    public PropertyNodeViewModel(string name, string typeName, string displayValue, string? capturedPath,
        IReadOnlyList<PropertyNodeViewModel> children)
    {
        Name = name;
        TypeName = typeName;
        DisplayValue = displayValue;
        CapturedPath = capturedPath;

        foreach (var child in children)
        {
            Children.Add(child);
        }
    }

    public string Name { get; }

    public string TypeName { get; }

    public string DisplayValue { get; }

    public string? CapturedPath { get; }

    public ObservableCollection<PropertyNodeViewModel> Children { get; } = [];
}
