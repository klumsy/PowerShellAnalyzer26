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
    private string _typeName;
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
        _typeName = typeName;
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

    public string TypeName => _typeName;

    public string Contents => _contents;

    public object? RawValue => _rawValue;

    private bool _isMarked;
    public bool IsMarked
    {
        get => _isMarked;
        internal set => SetProperty(ref _isMarked, value);
    }

    internal Type? CapturedScalarNoteType { get; set; }
    internal bool IsCapturedSequenceNote { get; set; }
    internal bool IsCapturedDictionaryNote { get; set; }
    internal bool IsStringDictionaryKey { get; set; }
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

    internal void RefreshCapturedScalarNote(object? value, string contents)
    {
        var valueChanged = !ReferenceEquals(_rawValue, value);
        _rawValue = value;
        RefreshContents(contents);
        if (valueChanged)
        {
            OnPropertyChanged(nameof(RawValue));
        }
    }

    private void RefreshCapturedCollectionItem(ConfirmedHierarchyItem item)
    {
        if (SetProperty(ref _typeName, item.TypeName, nameof(TypeName)))
        {
            OnPropertyChanged(nameof(MiddleText));
        }
        RefreshCapturedScalarNote(item.Value, item.Contents);
    }

    internal void RebindCapturedCollection(object replacement, ConfirmedHierarchyItem[] items)
    {
        _rawValue = replacement;
        _loadNextPage = null;
        IsLoadingPage = false;
        HierarchicalResultNodeViewModel[] NewItems() => items.Select(static item => item.CreateNode()).ToArray();

        if (items.Length == 0)
        {
            _loadChildren = null;
            Children.Clear();
            HasChildren = false;
        }
        else if (_loadChildren is not null)
        {
            _loadChildren = lifetime =>
            {
                lifetime.ThrowIfCancellationRequested();
                return NewItems();
            };
        }
        else if (Children.Count == 1 && Children[0].IsPlaceholder)
        {
            // The old load is already in flight. Publish the prepared capture, not its old values.
            CompleteLoading(NewItems());
        }
        else if (items[0].Shape == ResultHierarchyRowShape.Dictionary)
        {
            ReconcileDictionaryItems(items);
        }
        else
        {
            ReconcileSequenceSlots(items);
        }
        OnPropertyChanged(nameof(RawValue));
    }

    private void ReconcileSequenceSlots(ConfirmedHierarchyItem[] items)
    {
        var retained = 0;
        while (retained < Children.Count && retained < items.Length && Children[retained] is
               { IsContinuation: false, IsPlaceholder: false, Shape: ResultHierarchyRowShape.Sequence } row &&
               row.Name == items[retained].Name)
        {
            UpdateConfirmedSlot(retained, row, items[retained]);
            retained++;
        }

        // Sequence rows represent indices. Keep their captured nodes and replace only the unmatched tail.
        var oldCount = Children.Count;
        if (retained < items.Length)
        {
            var tail = items[retained..].Select(static item => item.CreateNode()).ToArray();
            tail[0].StartsBranch = retained == 0;
            Children.AddRange(tail);
        }
        if (retained < oldCount)
        {
            Children.RemoveRange(retained, oldCount - retained);
        }
        HasChildren = true;
    }

    private void ReconcileDictionaryItems(ConfirmedHierarchyItem[] items)
    {
        // Keep a surviving key's exact node so selection cannot move to a different key when positions change.
        var names = items.Select(static item => item.Name).ToHashSet(StringComparer.Ordinal);
        bool Survives(HierarchicalResultNodeViewModel row) => row.Shape == ResultHierarchyRowShape.Dictionary &&
            !row.IsContinuation && !row.IsPlaceholder && names.Contains(row.Name);
        if (Children.Any(Survives))
        {
            // Removing obsolete rows first lets the grid shift surviving selections without moving them.
            for (var index = Children.Count - 1; index >= 0; index--)
            {
                if (!Survives(Children[index]))
                {
                    Children.RemoveAt(index);
                }
            }
        }
        for (var index = 0; index < items.Length; index++)
        {
            var item = items[index];
            var previous = index;
            while (previous < Children.Count && (Children[previous].Shape != item.Shape || Children[previous].Name != item.Name ||
                   Children[previous].IsContinuation || Children[previous].IsPlaceholder))
            {
                previous++;
            }

            if (previous == Children.Count)
            {
                Children.Insert(index, item.CreateNode());
            }
            else
            {
                if (previous != index)
                {
                    Children.Move(previous, index);
                }
                UpdateConfirmedSlot(index, Children[index], item);
            }

            var row = Children[index];
            if (row.StartsBranch != (index == 0))
            {
                row.StartsBranch = index == 0;
                row.OnPropertyChanged(nameof(StartsBranch));
            }
        }
        if (Children.Count > items.Length)
        {
            Children.RemoveRange(items.Length, Children.Count - items.Length);
        }
        HasChildren = true;
    }

    private void UpdateConfirmedSlot(int index, HierarchicalResultNodeViewModel row, ConfirmedHierarchyItem item)
    {
        if (item.CanReuseValue(row.RawValue))
        {
            row.RefreshCapturedCollectionItem(item);
            return;
        }
        var replacement = item.CreateNode();
        replacement.StartsBranch = row.StartsBranch;
        Children[index] = replacement;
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
