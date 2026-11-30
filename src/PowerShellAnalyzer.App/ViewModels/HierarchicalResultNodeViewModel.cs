namespace PowerShellAnalyzer.App.ViewModels;

public sealed class HierarchicalResultNodeViewModel : ViewModelBase
{
    private readonly Lazy<IReadOnlyList<HierarchicalResultNodeViewModel>>? _children;

    public HierarchicalResultNodeViewModel(
        string name,
        string typeName,
        string contents,
        object? rawValue = null,
        Func<IReadOnlyList<HierarchicalResultNodeViewModel>>? loadChildren = null)
    {
        Name = name;
        TypeName = typeName;
        Contents = contents;
        RawValue = rawValue;

        _children = loadChildren is null ? null : new(loadChildren);
    }

    public string Name { get; }

    public string TypeName { get; }

    public string Contents { get; }

    public object? RawValue { get; }

    public bool HasChildren => _children is not null;

    public IReadOnlyList<HierarchicalResultNodeViewModel> Children => _children?.Value ?? [];
}
