using Avalonia.Collections;

namespace PowerShellAnalyzer.App.ViewModels;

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
        bool isPlaceholder = false)
    {
        Name = name;
        TypeName = typeName;
        Contents = contents;
        RawValue = rawValue;
        IsPlaceholder = isPlaceholder;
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
        Children.AddRange(children);
        Children.RemoveAt(0);
        HasChildren = Children.Count > 0;
    }
}
