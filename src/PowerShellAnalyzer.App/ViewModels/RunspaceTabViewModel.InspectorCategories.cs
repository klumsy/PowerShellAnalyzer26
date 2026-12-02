namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class RunspaceTabViewModel
{
    private bool _isInspectorCategorized;
    private readonly HashSet<string> _collapsedInspectorCategories = new(StringComparer.OrdinalIgnoreCase);
    private IReadOnlyList<object>? _categorizedSheetItems;

    public bool IsInspectorCategorized
    {
        get => _isInspectorCategorized;
        internal set => SetProperty(ref _isInspectorCategorized, value);
    }

    public IReadOnlyList<object> InspectorSheetItems => _inlineSheetItems ?? _categorizedSheetItems ?? InspectorEntries;
    public bool CanExpandInspectorCategories => HasToggleableInspectorCategory(expanded: false);
    public bool CanCollapseInspectorCategories => HasToggleableInspectorCategory(expanded: true);

    private bool HasToggleableInspectorCategory(bool expanded) => IsInspectorCategorized &&
        string.IsNullOrWhiteSpace(InspectorSearchText) && _categorizedSheetItems is { } items &&
        items.OfType<InspectorCategoryHeader>().Any(header => header.CanToggle && header.IsExpanded == expanded);

    internal (PropertyEntryViewModel[] Rows, IReadOnlyList<object>? Categories) ProjectInspectorCategories(
        PropertyEntryViewModel[] matching, bool isFiltering)
    {
        var pinned = matching.Where(entry => entry.IsPinned).ToArray();
        if (!IsInspectorCategorized || matching.Length == 0)
        {
            return (pinned.Length == 0 ? matching : [.. pinned, .. matching.Where(entry => !entry.IsPinned)], null);
        }

        List<object> items = [.. pinned];
        List<PropertyEntryViewModel> rows = [.. pinned];
        foreach (var group in matching.Where(entry => !entry.IsPinned).GroupBy(entry => entry.Category ?? "Misc", StringComparer.OrdinalIgnoreCase)
            .OrderBy(group => group.Key.Equals("Misc", StringComparison.OrdinalIgnoreCase))
            .ThenBy(group => group.Key, StringComparer.OrdinalIgnoreCase))
        {
            var name = group.Key.Equals("Misc", StringComparison.OrdinalIgnoreCase) ? "Misc" : group.Key;
            var expanded = isFiltering || !_collapsedInspectorCategories.Contains(name);
            items.Add(new InspectorCategoryHeader(name, expanded, !isFiltering, group.Count()));
            if (expanded)
            {
                items.AddRange(group);
                rows.AddRange(group);
            }
        }
        return (rows.ToArray(), items);
    }

    internal bool SetInspectorCategoryExpanded(InspectorCategoryHeader header, bool expanded)
    {
        if (!IsInspectorCategorized || !header.CanToggle || !string.IsNullOrWhiteSpace(InspectorSearchText) ||
            !InspectorSheetItems.Any(item => ReferenceEquals(item, header)))
        {
            return false;
        }
        return UpdateCategoryPreference(header.Name, expanded);
    }

    internal bool SetInspectorCategoriesExpanded(bool expanded)
    {
        if (!(expanded ? CanExpandInspectorCategories : CanCollapseInspectorCategories))
        {
            return false;
        }
        var changed = false;
        foreach (var header in InspectorSheetItems.OfType<InspectorCategoryHeader>())
        {
            if (header.CanToggle)
            {
                changed |= UpdateCategoryPreference(header.Name, expanded);
            }
        }
        return changed;
    }

    private bool UpdateCategoryPreference(string name, bool expanded) => expanded
        ? _collapsedInspectorCategories.Remove(name) : _collapsedInspectorCategories.Add(name);

    internal void PublishInspectorSheet(IReadOnlyList<PropertyEntryViewModel> rows, IReadOnlyList<object>? categories = null)
    {
        var previous = InspectorSheetItems;
        if (!InspectorEntries.SequenceEqual(rows))
        {
            InspectorEntries = rows;
        }
        if (categories is null || _categorizedSheetItems?.SequenceEqual(categories) != true)
        {
            _categorizedSheetItems = categories;
        }
        ProjectInlineInspectorSheet();
        NotifyInspectorSheetReplacement(previous);
    }

    private void NotifyInspectorSheetReplacement(IReadOnlyList<object> previous)
    {
        if (!ReferenceEquals(previous, InspectorSheetItems))
        {
            OnPropertyChanged(nameof(InspectorSheetItems));
            OnPropertyChanged(nameof(CanExpandInspectorCategories));
            OnPropertyChanged(nameof(CanCollapseInspectorCategories));
            NotifyInlineSheetSelection();
        }
    }
}

public sealed record InspectorCategoryHeader(string Name, bool IsExpanded, bool CanToggle, int Count)
{
    public string ActionLabel => IsExpanded ? $"Collapse {Name}" : $"Expand {Name}";
    public string CountLabel => $"{Count} {(CanToggle ? "" : "matching ")}{(Count == 1 ? "property" : "properties")}";
}
