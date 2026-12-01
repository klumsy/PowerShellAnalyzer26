namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class OwnedScriptDebuggerViewModel
{
    private bool _watchFilterOpen;
    private bool _showPinnedWatchesOnly;
    private string _watchFilterText = string.Empty;
    private WatchRow[]? _filteredWatches;

    public bool IsWatchFilterOpen
    {
        get => _watchFilterOpen;
        set
        {
            if (!IsEditingWatch && SetProperty(ref _watchFilterOpen, value) && !value)
            {
                WatchFilterText = string.Empty;
            }
        }
    }

    public bool ShowPinnedWatchesOnly
    {
        get => _showPinnedWatchesOnly;
        set
        {
            if (!IsEditingWatch && SetProperty(ref _showPinnedWatchesOnly, value))
            {
                ProjectVisibleWatches();
            }
        }
    }

    public string WatchFilterText
    {
        get => _watchFilterText;
        set
        {
            if (!IsEditingWatch && SetProperty(ref _watchFilterText, value ?? string.Empty))
            {
                ProjectVisibleWatches();
            }
        }
    }

    public IReadOnlyList<WatchRow> VisibleWatches => _filteredWatches is { } watches ? watches : Watches;
    public bool IsWatchFiltered => _filteredWatches is not null;
    public string WatchFilterCount => $"{VisibleWatches.Count} of {Watches.Count}";
    public bool HasNoMatchingWatches => _filteredWatches is { Length: 0 };

    private bool MatchesWatchText(WatchRow row) => row.Expression.Contains(WatchFilterText.Trim(), StringComparison.OrdinalIgnoreCase);

    private void ProjectVisibleWatches()
    {
        var prior = _filteredWatches;
        var next = ShowPinnedWatchesOnly || !string.IsNullOrWhiteSpace(WatchFilterText) ? Watches.Where(row =>
            (!ShowPinnedWatchesOnly || row.IsPinned) && MatchesWatchText(row)).ToArray() : null;
        if (next is null ? prior is not null : prior is null || !prior.SequenceEqual(next))
        {
            _filteredWatches = next;
            if (_selectedWatch is { } selected && !VisibleWatches.Contains(selected))
            {
                SelectedWatch = null;
            }
            OnPropertyChanged(nameof(VisibleWatches));
            OnPropertyChanged(nameof(IsWatchFiltered));
            OnPropertyChanged(nameof(HasNoMatchingWatches));
        }
        OnPropertyChanged(nameof(WatchFilterCount));
        NotifyWatchActions();
    }

    private void RevealAddedOrEditedWatch(WatchRow row)
    {
        // An explicit add, edit or pin from Locals must not leave its new row hidden.
        if (!row.IsPinned)
        {
            ShowPinnedWatchesOnly = false;
        }
        if (!MatchesWatchText(row))
        {
            WatchFilterText = string.Empty;
        }
        ProjectVisibleWatches();
        SelectedWatch = row;
    }
}
