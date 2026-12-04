using System.Collections.ObjectModel;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed class PropertyNodeViewModel : ViewModelBase
{
    private readonly Action<bool>? _expansionChanged;
    private bool _isExpanded;
    private bool _isLoadingCollectionPage;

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
    internal CapturedInspectionValue? CapturedValue { get; init; }
    internal CapturedInspectionValue? CollectionDrillValue { get; init; }
    internal CapturedInspectionValue? DrillValue => CapturedValue ?? CollectionDrillValue;
    internal bool HasCapturedChildren { get; init; }
    internal bool HasCapturedCollectionItems { get; init; }
    public bool CanEditNestedNote { get; init; }
    public bool CanEditNestedCollection { get; init; }
    internal InspectorTreeEditKind TreeEditKind { get; init; }
    public bool CanOpenTreeEditor => TreeEditKind != InspectorTreeEditKind.None;
    public string TreeEditAction => TreeEditKind == InspectorTreeEditKind.Items ? "Edit Items" : "Set Value";
    public string TreeEditHint => $"{TreeEditAction} (Ctrl or Cmd+Enter on the row)";
    public bool MatchesInspectorFilter { get; init; }
    internal bool HasInspectorFilterMatch { get; init; }

    internal IObjectInspectionCollectionContinuation? CollectionContinuation { get; private set; }

    public bool IsCollectionPage => CollectionContinuation is not null;

    public string CollectionPageLabel => _isLoadingCollectionPage ? "Loading..." : "Load more";

    internal bool IsLoadingCollectionPage
    {
        get => _isLoadingCollectionPage;
        set
        {
            if (SetProperty(ref _isLoadingCollectionPage, value))
            {
                OnPropertyChanged(nameof(CollectionPageLabel));
            }
        }
    }

    internal static PropertyNodeViewModel CollectionPage(IObjectInspectionCollectionContinuation continuation) =>
        new("Load more", string.Empty, string.Empty, null, [], string.Empty, false, null)
            { CollectionContinuation = continuation };

    internal void AdvanceCollectionPage(IObjectInspectionCollectionContinuation continuation) => CollectionContinuation = continuation;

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

internal enum InspectorTreeEditKind { None, Value, Items }
