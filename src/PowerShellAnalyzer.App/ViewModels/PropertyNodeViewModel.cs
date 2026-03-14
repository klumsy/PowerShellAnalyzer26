using System.Collections.ObjectModel;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed class PropertyNodeViewModel
{
    public PropertyNodeViewModel(string name, string typeName, string displayValue, IReadOnlyList<PropertyNodeViewModel>? children = null)
    {
        Name = name;
        TypeName = typeName;
        DisplayValue = displayValue;

        if (children is not null)
        {
            foreach (var child in children)
            {
                Children.Add(child);
            }
        }
    }

    public string Name { get; }

    public string TypeName { get; }

    public string DisplayValue { get; }

    public ObservableCollection<PropertyNodeViewModel> Children { get; } = [];
}
