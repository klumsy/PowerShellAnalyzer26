using Avalonia.Collections;

namespace PowerShellAnalyzer.App.ViewModels;

public enum ResultHierarchyRowShape
{
    Sequence,
    Dictionary,
    Properties,
}

public sealed class HierarchicalResultNodeViewModel : ViewModelBase
{
    private Func<IReadOnlyList<HierarchicalResultNodeViewModel>>? _loadChildren;
    private bool _hasChildren;

    public HierarchicalResultNodeViewModel(
        string name,
        string typeName,
        string contents,
        object? rawValue = null,
        Func<IReadOnlyList<HierarchicalResultNodeViewModel>>? loadChildren = null,
        bool isPlaceholder = false,
        ResultHierarchyRowShape shape = ResultHierarchyRowShape.Sequence)
    {
        Name = name;
        TypeName = typeName;
        Contents = contents;
        RawValue = rawValue;
        IsPlaceholder = isPlaceholder;
        Shape = shape;
        _loadChildren = loadChildren;
        _hasChildren = loadChildren is not null;
        if (_hasChildren)
        {
            Children.Add(new("(loading)", string.Empty, string.Empty, isPlaceholder: true));
        }
    }

    public string Name { get; }

    public string TypeName { get; }

    public string Contents { get; }

    public object? RawValue { get; }

    public bool IsPlaceholder { get; }

    public ResultHierarchyRowShape Shape { get; }

    public bool UsesKeyValueLayout => Shape == ResultHierarchyRowShape.Dictionary;

    public bool StartsBranch { get; private set; }

    public string FirstHeading => Shape switch
    {
        ResultHierarchyRowShape.Dictionary => "Key",
        ResultHierarchyRowShape.Properties => "Property",
        _ => "Index",
    };

    public string MiddleHeading => UsesKeyValueLayout ? "Value" : "Class";

    public string MiddleText => UsesKeyValueLayout ? Contents : TypeName;

    public bool HasChildren
    {
        get => _hasChildren;
        private set => SetProperty(ref _hasChildren, value);
    }

    public AvaloniaList<HierarchicalResultNodeViewModel> Children { get; } = [];

    internal Func<IReadOnlyList<HierarchicalResultNodeViewModel>>? TakeLoader()
    {
        var loader = _loadChildren;
        _loadChildren = null;
        return loader;
    }

    internal void CompleteLoading(IReadOnlyList<HierarchicalResultNodeViewModel> children)
    {
        // Retain the same observable list and don't briefly expose an empty expanded branch.
        if (children.Count > 0 && !children[0].IsPlaceholder)
        {
            children[0].StartsBranch = true;
        }
        Children.AddRange(children);
        Children.RemoveAt(0);
        HasChildren = Children.Count > 0;
    }
}
