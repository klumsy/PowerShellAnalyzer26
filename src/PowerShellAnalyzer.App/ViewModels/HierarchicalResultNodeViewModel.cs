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
    private string _contents;
    private object? _rawValue;
    private Func<CancellationToken, IReadOnlyList<HierarchicalResultNodeViewModel>>? _loadChildren;
    private Func<CancellationToken, IReadOnlyList<HierarchicalResultNodeViewModel>>? _loadNextPage;
    private bool _hasChildren;
    private bool _isLoadingPage;

    public HierarchicalResultNodeViewModel(
        string name,
        string typeName,
        string contents,
        object? rawValue = null,
        Func<CancellationToken, IReadOnlyList<HierarchicalResultNodeViewModel>>? loadChildren = null,
        bool isPlaceholder = false,
        ResultHierarchyRowShape shape = ResultHierarchyRowShape.Sequence)
    {
        Name = name;
        TypeName = typeName;
        _contents = contents;
        _rawValue = rawValue;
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

    public string Contents => _contents;

    public object? RawValue => _rawValue;

    internal Type? CapturedScalarNoteType { get; set; }
    internal bool HasPassiveObjectCaption { get; init; }

    public bool IsPlaceholder { get; }

    public bool IsContinuation { get; private init; }

    public bool IsLoadingPage
    {
        get => _isLoadingPage;
        private set
        {
            if (SetProperty(ref _isLoadingPage, value))
            {
                OnPropertyChanged(nameof(PageActionText));
            }
        }
    }

    public string PageActionText => IsLoadingPage ? "Loading..." : "Load more";

    public ResultHierarchyRowShape Shape { get; }

    public bool UsesKeyValueLayout => Shape == ResultHierarchyRowShape.Dictionary;

    public bool UsesSpanningLayout => UsesKeyValueLayout || IsContinuation;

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

    internal void RefreshCapturedScalarNote(object value, string contents)
    {
        var valueChanged = !ReferenceEquals(_rawValue, value);
        _rawValue = value;
        RefreshContents(contents);
        if (valueChanged)
        {
            OnPropertyChanged(nameof(RawValue));
        }
    }

    internal void RefreshContents(string contents)
    {
        if (SetProperty(ref _contents, contents, nameof(Contents)) && UsesKeyValueLayout)
        {
            OnPropertyChanged(nameof(MiddleText));
        }
    }

    internal static HierarchicalResultNodeViewModel Continuation(
        ResultHierarchyRowShape shape, Func<CancellationToken, IReadOnlyList<HierarchicalResultNodeViewModel>> readNext) =>
        new("...", string.Empty, string.Empty, shape: shape) { IsContinuation = true, _loadNextPage = readNext };

    internal Func<CancellationToken, IReadOnlyList<HierarchicalResultNodeViewModel>>? TakeNextPage()
    {
        var loader = _loadNextPage;
        if (loader is not null)
        {
            _loadNextPage = null;
            IsLoadingPage = true;
        }
        return loader;
    }

    internal Func<CancellationToken, IReadOnlyList<HierarchicalResultNodeViewModel>>? TakeLoader()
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

    internal void AppendPage(HierarchicalResultNodeViewModel continuation, IReadOnlyList<HierarchicalResultNodeViewModel> page)
    {
        var at = Children.Count - 1;
        if (at < 0 || !ReferenceEquals(Children[at], continuation))
        {
            return;
        }

        // Insert first so earlier index paths and the parent's disclosure remain stable.
        Children.InsertRange(at, page);
        Children.RemoveAt(at + page.Count);
        HasChildren = Children.Count > 0;
    }
}
