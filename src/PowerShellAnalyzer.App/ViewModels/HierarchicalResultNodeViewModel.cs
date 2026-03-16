using System.Collections.ObjectModel;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed class HierarchicalResultNodeViewModel : ViewModelBase
{
    public HierarchicalResultNodeViewModel(
        string name,
        string typeName,
        string contents,
        object? rawValue = null,
        IEnumerable<HierarchicalResultNodeViewModel>? children = null)
    {
        Name = name;
        TypeName = typeName;
        Contents = contents;
        RawValue = rawValue;

        foreach (var child in children ?? Array.Empty<HierarchicalResultNodeViewModel>())
        {
            Children.Add(child);
        }
    }

    public string Name { get; }

    public string TypeName { get; }

    public string Contents { get; }

    public object? RawValue { get; }

    public ObservableCollection<HierarchicalResultNodeViewModel> Children { get; } = [];
}
