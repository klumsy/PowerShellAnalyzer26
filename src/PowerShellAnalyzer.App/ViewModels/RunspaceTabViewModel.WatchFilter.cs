using System.Collections.Specialized;
using System.ComponentModel;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class RunspaceTabViewModel
{
    private readonly HashSet<DebuggerWatchEntryViewModel> _trackedWatchRows = [];
    private DebuggerWatchEntryViewModel[]? _filteredWatchRows;
    private bool _isWatchFilterOpen;
    private string? _watchFilter;

    public bool IsWatchFilterOpen
    {
        get => _isWatchFilterOpen;
        set
        {
            if (SetProperty(ref _isWatchFilterOpen, value) && !value)
            {
                WatchFilter = string.Empty;
            }
        }
    }

    public string? WatchFilter
    {
        get => _watchFilter;
        set
        {
            if (SetProperty(ref _watchFilter, value))
            {
                ApplyWatchFilter();
            }
        }
    }

    public IReadOnlyList<DebuggerWatchEntryViewModel> VisibleWatchEntries => _filteredWatchRows is { } rows ? rows : WatchEntries;
    public bool HasNoMatchingWatches => _filteredWatchRows is { Length: 0 };
    public DebuggerWatchEntryViewModel? SelectedVisibleWatchEntry =>
        SelectedWatchEntry is { } entry && VisibleWatchEntries.Contains(entry) ? entry : null;

    internal bool IsApplyingWatchFilter { get; private set; }

    internal void SelectWatchIfShown(DebuggerWatchEntryViewModel entry)
    {
        if (VisibleWatchEntries.Contains(entry) || PinnedWatchEntries.Contains(entry))
        {
            SelectedWatchEntry = entry;
        }
        else if (ReferenceEquals(SelectedWatchEntry, entry))
        {
            SelectedWatchEntry = null;
        }
    }

    private void OnWatchEntriesChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.Action != NotifyCollectionChangedAction.Move)
        {
            foreach (var row in _trackedWatchRows.Except(WatchEntries).ToArray())
            {
                row.PropertyChanged -= OnWatchRowPropertyChanged;
                _trackedWatchRows.Remove(row);
            }
            foreach (var row in WatchEntries.Where(_trackedWatchRows.Add))
            {
                row.PropertyChanged += OnWatchRowPropertyChanged;
            }
        }

        ApplyWatchFilter();
        OnPropertyChanged(nameof(DebuggerPinnedWatchSummary));
        OnPropertyChanged(nameof(DebuggerStateSummary));
    }

    private void OnWatchRowPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_filteredWatchRows is not null && e.PropertyName == nameof(DebuggerWatchEntryViewModel.Expression))
        {
            ApplyWatchFilter();
        }
    }

    private void ApplyWatchFilter()
    {
        var term = WatchFilter?.Trim();
        var rows = string.IsNullOrEmpty(term) ? null : WatchEntries.Where(entry =>
            entry.Expression.Contains(term, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (rows is null ? _filteredWatchRows is not null :
            _filteredWatchRows is null || !_filteredWatchRows.SequenceEqual(rows))
        {
            _filteredWatchRows = rows;
            IsApplyingWatchFilter = true;
            try
            {
                OnPropertyChanged(nameof(VisibleWatchEntries));
                if (SelectedWatchEntry is { } selected && !VisibleWatchEntries.Contains(selected) &&
                    !PinnedWatchEntries.Contains(selected))
                {
                    SelectedWatchEntry = null;
                }
                OnPropertyChanged(nameof(SelectedVisibleWatchEntry));
                OnPropertyChanged(nameof(HasNoMatchingWatches));
            }
            finally
            {
                IsApplyingWatchFilter = false;
            }
        }
        OnPropertyChanged(nameof(DebuggerWatchSummary));
    }
}
