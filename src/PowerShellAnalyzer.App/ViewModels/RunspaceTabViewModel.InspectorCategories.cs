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

    public IReadOnlyList<object> InspectorSheetItems => _categorizedSheetItems ?? InspectorEntries;

    internal (PropertyEntryViewModel[] Rows, IReadOnlyList<object>? Categories) ProjectInspectorCategories(
        PropertyEntryViewModel[] matching, bool isFiltering)
    {
        if (!IsInspectorCategorized || matching.Length == 0)
        {
            return (matching, null);
        }

        List<object> items = [];
        List<PropertyEntryViewModel> rows = [];
        foreach (var group in matching.GroupBy(entry => entry.Category ?? "Misc", StringComparer.OrdinalIgnoreCase)
            .OrderBy(group => group.Key.Equals("Misc", StringComparison.OrdinalIgnoreCase))
            .ThenBy(group => group.Key, StringComparer.OrdinalIgnoreCase))
        {
            var name = group.Key.Equals("Misc", StringComparison.OrdinalIgnoreCase) ? "Misc" : group.Key;
            var expanded = isFiltering || !_collapsedInspectorCategories.Contains(name);
            items.Add(new InspectorCategoryHeader(name, expanded, !isFiltering));
            if (expanded)
            {
                items.AddRange(group);
                rows.AddRange(group);
            }
        }
        return (rows.ToArray(), items);
    }

    internal bool ToggleInspectorCategory(InspectorCategoryHeader header)
    {
        if (!IsInspectorCategorized || !header.CanToggle || !string.IsNullOrWhiteSpace(InspectorSearchText) ||
            !InspectorSheetItems.Any(item => ReferenceEquals(item, header)))
        {
            return false;
        }
        if (!_collapsedInspectorCategories.Add(header.Name))
        {
            _collapsedInspectorCategories.Remove(header.Name);
        }
        return true;
    }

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
        if (!ReferenceEquals(previous, InspectorSheetItems))
        {
            OnPropertyChanged(nameof(InspectorSheetItems));
        }
    }
}

public sealed record InspectorCategoryHeader(string Name, bool IsExpanded, bool CanToggle)
{
    public string ActionLabel => IsExpanded ? $"Collapse {Name}" : $"Expand {Name}";
}
