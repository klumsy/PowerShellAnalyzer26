using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class RunspaceTabViewModel
{
    private readonly HashSet<string> _expandedInlinePropertyPaths = new(StringComparer.Ordinal);
    private bool _rootItemsCollapsed;
    private IReadOnlyList<object>? _inlineSheetItems;
    private string? _inlineSelectionPath;

    public object? InspectorSheetSelection => (object?)FindInlineSheetRow(_inlineSelectionPath) ?? SelectedInspectorEntry;
    internal string? InlineSelectionPath => _inlineSelectionPath;

    internal InspectorInlineRowViewModel? FindInlineSheetRow(string? path) => path is null ? null :
        _inlineSheetItems?.OfType<InspectorInlineRowViewModel>().FirstOrDefault(row => row.Node.CapturedPath == path);

    internal IEnumerable<PropertyEntryViewModel> FilterInspectorSheetEntries(string filter)
    {
        if (filter.Length == 0) return CapturedInspectorEntries;
        var containingPaths = PropertyTree.SelectMany(static root => root.Children)
            .Where(branch => branch.Children.Any(child => child.HasInspectorFilterMatch))
            .Select(branch => branch.CapturedPath).ToHashSet(StringComparer.Ordinal);
        return CapturedInspectorEntries.Where(entry => MatchesInspectorFilter(filter, entry.Name, entry.TypeName, entry.DisplayValue) ||
            containingPaths.Contains(entry.CapturedPath));
    }

    internal object? FindInspectorSheetFilterTarget()
    {
        var filter = InspectorSearchText.Trim();
        if (filter.Length == 0) return InspectorSheetSelection ?? InspectorEntries.FirstOrDefault();
        return InspectorSheetSelection is { } selected && Matches(selected) ? selected : InspectorSheetItems.FirstOrDefault(Matches);

        bool Matches(object item) => item switch
        {
            PropertyEntryViewModel entry => MatchesInspectorFilter(filter, entry.Name, entry.TypeName, entry.DisplayValue),
            InspectorInlineRowViewModel row => row.IsFilterMatch,
            _ => false
        };
    }

    internal void ClearInlineInspectorState()
    {
        _expandedInlinePropertyPaths.Clear();
        _rootItemsCollapsed = false;
        SetInlineSelectionPath(null);
    }

    internal void SetInlineSelectionPath(string? path)
    {
        if (path == _inlineSelectionPath) return;
        _inlineSelectionPath = path;
        NotifyInlineSheetSelection();
    }

    internal void NotifyInlineSheetSelection() => OnPropertyChanged(nameof(InspectorSheetSelection));

    internal bool CanRevealInspectorSheetTrail(IReadOnlyList<PropertyNodeViewModel> trail)
    {
        if (trail.Count == 0 || trail[^1].CapturedPath is not { } path ||
            !IsInlineRootCollection(trail[0]) &&
            (trail.Count < 2 || trail[1].CapturedPath is not { } root || !CapturedInspectorEntries.Any(entry => entry.CapturedPath == root)))
            return false;

        return string.IsNullOrWhiteSpace(InspectorSearchText) || FindInspectorSheetPath(path) is not null;
    }

    internal static bool IsInlineRootCollection(PropertyNodeViewModel node) =>
        node is { CapturedPath: CapturedPropertyPath.Root, HasCapturedCollectionItems: true, Children.Count: > 0 };

    internal object? FindInspectorSheetPath(string path) =>
        (object?)FindInlineSheetRow(path) ?? InspectorEntries.FirstOrDefault(entry => entry.CapturedPath == path);

    internal object? ExpandInspectorSheetTrail(IReadOnlyList<PropertyNodeViewModel> trail)
    {
        if (!CanRevealInspectorSheetTrail(trail) || trail[^1].CapturedPath is not { } path) return null;
        var isCollection = IsInlineRootCollection(trail[0]);
        if (!isCollection && !InspectorEntries.Any(entry => entry.CapturedPath == trail[1].CapturedPath)) return null;
        if (FindInspectorSheetPath(path) is { } existing) return existing;

        // Publish once after opening only the needed ancestors, so selection never follows an intermediate row.
        if (isCollection) _rootItemsCollapsed = false;
        for (var index = 1; index < trail.Count - 1; index++)
        {
            if (trail[index].CapturedPath is { } ancestor) _expandedInlinePropertyPaths.Add(ancestor);
        }
        RefreshInlineInspectorSheet();
        return FindInspectorSheetPath(path);
    }

    internal bool SetInlineInspectorExpanded(object item, bool expanded)
    {
        if (!InspectorSheetItems.Any(candidate => ReferenceEquals(item, candidate))) return false;
        if (item is InspectorInlineRowViewModel { IsRootCollectionHeader: true, CanToggleExpansion: true } collection)
        {
            if (collection.IsExpanded == expanded) return false;
            _rootItemsCollapsed = !expanded;
            RefreshInlineInspectorSheet();
            return true;
        }
        var path = item switch
        {
            PropertyEntryViewModel { CanToggleInlineExpansion: true } root => root.CapturedPath,
            InspectorInlineRowViewModel { CanToggleExpansion: true } child => child.Node.CapturedPath,
            _ => null
        };
        if (path is null || !(expanded ? _expandedInlinePropertyPaths.Add(path) : _expandedInlinePropertyPaths.Remove(path))) return false;
        RefreshInlineInspectorSheet();
        return true;
    }

    internal void RefreshInlineInspectorSheet()
    {
        var previous = InspectorSheetItems;
        ProjectInlineInspectorSheet();
        NotifyInspectorSheetReplacement(previous);
    }

    private void ProjectInlineInspectorSheet()
    {
        var roots = PropertyTree.SelectMany(static root => root.Children).Where(node => node is { CapturedPath: not null, Children.Count: > 0 })
            .ToLookup(node => node.CapturedPath!, StringComparer.Ordinal);
        var original = _categorizedSheetItems ?? InspectorEntries;
        var firstUnpinned = 0;
        List<object>? rows = null;
        var searching = !string.IsNullOrWhiteSpace(InspectorSearchText);
        if (PropertyTree.FirstOrDefault(IsInlineRootCollection) is { } collection &&
            (!searching || collection.Children.Any(child => child.HasInspectorFilterMatch)))
        {
            // The collection items are a branch of the captured object, not CLR properties of the container.
            firstUnpinned = original.TakeWhile(item => item is PropertyEntryViewModel { IsPinned: true }).Count();
            rows = [.. original.Take(firstUnpinned)];
            var expanded = searching || !_rootItemsCollapsed;
            rows.Add(new InspectorInlineRowViewModel(collection, CapturedPropertyPath.Root, depth: 0, expanded,
                matchingOnly: searching, searchExpanded: searching, isRootCollectionHeader: true));
            if (expanded) AppendChildren(collection, depth: 1, rows, searching);
        }

        for (var index = firstUnpinned; index < original.Count; index++)
        {
            var item = original[index];
            rows?.Add(item);
            if (item is not PropertyEntryViewModel entry) continue;
            var branch = roots[entry.CapturedPath].FirstOrDefault();
            var searchExpanded = branch?.Children.Any(child => child.HasInspectorFilterMatch) == true;
            entry.SetInlineExpansion(branch is not null,
                searchExpanded || branch is not null && _expandedInlinePropertyPaths.Contains(entry.CapturedPath), searchExpanded);
            if (!entry.IsExpandedInline || branch is null) continue;

            // Keep the existing root/category projection when every branch is closed.
            rows ??= [.. original.Take(index + 1)];
            AppendChildren(branch, depth: 1, rows, searchExpanded);
        }
        _inlineSheetItems = rows;

        void AppendChildren(PropertyNodeViewModel branch, int depth, List<object> destination, bool matchingOnly)
        {
            foreach (var child in branch.Children)
            {
                if (matchingOnly && !child.HasInspectorFilterMatch) continue;
                var searchExpanded = matchingOnly && child.Children.Any(node => node.HasInspectorFilterMatch);
                var isExpanded = searchExpanded || !matchingOnly && child.CapturedPath is { } path && child.Children.Count > 0 &&
                    _expandedInlinePropertyPaths.Contains(path);
                destination.Add(new InspectorInlineRowViewModel(child, branch.CapturedPath!, depth, isExpanded, matchingOnly, searchExpanded));
                if (isExpanded) AppendChildren(child, depth + 1, destination, matchingOnly);
            }
        }
    }
}

public sealed class InspectorInlineRowViewModel(PropertyNodeViewModel node, string parentPath, int depth, bool expanded,
    bool matchingOnly = false, bool searchExpanded = false, bool isRootCollectionHeader = false) : ViewModelBase
{
    public PropertyNodeViewModel Node { get; } = node;
    public bool IsRootCollectionHeader { get; } = isRootCollectionHeader;
    public string Name => IsRootCollectionHeader ? "Items" : Node.Name;
    public bool IsFilterMatch => !IsRootCollectionHeader && Node.MatchesInspectorFilter;
    internal string ParentPath { get; } = parentPath;
    public double IndentWidth { get; } = Math.Min(depth, 4) * 10;
    public bool CanExpand => Node.CapturedPath is not null && Node.Children.Count > 0 && (!matchingOnly || searchExpanded);
    public bool CanToggleExpansion => CanExpand && !searchExpanded;
    public bool IsExpanded { get; } = expanded;
    public string ExpansionLabel => searchExpanded ? $"Matches inside {Name}" : $"{(IsExpanded ? "Collapse" : "Expand")} {Name}";
}
