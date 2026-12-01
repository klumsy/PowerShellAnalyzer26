using System.Collections.ObjectModel;
using System.Globalization;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class RunspaceTabViewModel
{
    public ObservableCollection<TracepointHitViewModel> TraceCaptures { get; } = [];
    private ObservableCollection<TracepointHitViewModel>? _filteredTraceCaptures;
    private string[] _traceFilterTerms = [];
    private string _traceFilter = string.Empty;

    public IReadOnlyList<TracepointHitViewModel> VisibleTraceCaptures => _filteredTraceCaptures ?? TraceCaptures;
    public bool HasTraceFilterText => TraceFilter.Length != 0;
    public bool HasNoTraceMatches => _filteredTraceCaptures is { Count: 0 } && HasTraceCaptures;
    public string TraceFilter
    {
        get => _traceFilter;
        set
        {
            var text = value ?? string.Empty;
            if (string.Equals(_traceFilter, text, StringComparison.Ordinal))
            {
                return;
            }

            _traceFilter = text;
            _traceFilterTerms = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            var next = _traceFilterTerms.Length == 0 ? null
                : new ObservableCollection<TracepointHitViewModel>(TraceCaptures.Where(MatchesTraceFilter));
            if (SelectedTraceCapture is { } selected && next is not null && !next.Contains(selected))
            {
                SelectedTraceCapture = null;
            }
            _filteredTraceCaptures = next;
            OnPropertyChanged(nameof(VisibleTraceCaptures));
            OnPropertyChanged(nameof(TraceFilter));
            OnPropertyChanged(nameof(HasTraceFilterText));
            NotifyTraceFilterCountChanged();
        }
    }

    private TracepointHitViewModel? _selectedTraceCapture;
    public TracepointHitViewModel? SelectedTraceCapture
    {
        get => _selectedTraceCapture;
        set
        {
            if (value is null || VisibleTraceCaptures.Contains(value))
            {
                SetProperty(ref _selectedTraceCapture, value);
            }
        }
    }

    private bool _isTraceResultsMode;
    public bool IsTraceResultsMode
    {
        get => _isTraceResultsMode;
        set
        {
            if (SetProperty(ref _isTraceResultsMode, value))
            {
                OnPropertyChanged(nameof(ShowGroupedResults));
                OnPropertyChanged(nameof(ShowHierarchicalResults));
            }
        }
    }

    public bool ShowGroupedResults => !IsTraceResultsMode && IsGroupedResultsMode;
    public bool ShowHierarchicalResults => !IsTraceResultsMode && IsHierarchicalResultsMode;
    internal bool PrefersTraceValuesPane { get; set; }
    public bool HasTraceCaptures => TraceCaptures.Count > 0;
    public string TraceToggleLabel => HasTraceCaptures ? $"Trace ({TraceCaptures.Count})" : "Trace";
    public string TraceSummary => _filteredTraceCaptures is { } matches
        ? $"{matches.Count} of {TraceCaptures.Count} captures shown"
        : HasTraceCaptures
            ? $"{TraceCaptures.Count} capture{(TraceCaptures.Count == 1 ? string.Empty : "s")} from the current execution."
            : "Trace captures are separate from pipeline output.";

    private string _traceLimitNotice = string.Empty;
    public string TraceLimitNotice
    {
        get => _traceLimitNotice;
        private set
        {
            if (SetProperty(ref _traceLimitNotice, value))
            {
                OnPropertyChanged(nameof(HasTraceLimitNotice));
            }
        }
    }

    public bool HasTraceLimitNotice => TraceLimitNotice.Length > 0;

    internal void RecordTracepointHit(TracepointHitEvent trace)
    {
        var row = new TracepointHitViewModel(TraceCaptures.Count + 1, trace.Hit, trace.Timestamp);
        TraceCaptures.Add(row);
        if (_filteredTraceCaptures is { } matches)
        {
            if (MatchesTraceFilter(row))
            {
                matches.Add(row);
            }
        }
        else if (TraceCaptures.Count == 1)
        {
            SelectedTraceCapture = row;
        }
        NotifyTraceCountChanged();
    }

    internal void ReportTracepointLimit(int limit) =>
        TraceLimitNotice = $"Capture limit reached ({limit:N0}). Additional hits were not collected.";

    internal void ClearTraceCaptures()
    {
        SelectedTraceCapture = null;
        TraceCaptures.Clear();
        _filteredTraceCaptures?.Clear();
        TraceLimitNotice = string.Empty;
        NotifyTraceCountChanged();
    }

    private void NotifyTraceCountChanged()
    {
        OnPropertyChanged(nameof(HasTraceCaptures));
        OnPropertyChanged(nameof(TraceToggleLabel));
        NotifyTraceFilterCountChanged();
    }

    private void NotifyTraceFilterCountChanged()
    {
        OnPropertyChanged(nameof(TraceSummary));
        OnPropertyChanged(nameof(HasNoTraceMatches));
    }

    private bool MatchesTraceFilter(TracepointHitViewModel capture)
    {
        foreach (var term in _traceFilterTerms)
        {
            if (!Contains(capture.Description, term) && !Contains(capture.Path, term) &&
                !capture.Values.Any(value => Contains(value.Name, term) || Contains(value.TypeName, term) ||
                    value.IsAvailable && Contains(value.DisplayValue, term)))
            {
                return false;
            }
        }

        return true;

        static bool Contains(string text, string term) => text.Contains(term, StringComparison.OrdinalIgnoreCase);
    }
}

public sealed class TracepointHitViewModel(int number, TracepointHit hit, DateTimeOffset timestamp)
{
    public int Number { get; } = number;
    public string Path { get; } = hit.Path;
    public int Line { get; } = hit.Line;
    public string Location => CanNavigate ? $"{System.IO.Path.GetFileName(Path)}:{Line}" : "Source unavailable";
    public string Time => timestamp.ToLocalTime().ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture);
    public string Description { get; } = string.IsNullOrWhiteSpace(hit.Message) ? $"Tracepoint #{hit.BreakpointId}" : hit.Message;
    public string HitDetails { get; } = hit.OwnedVisit is { } visit
        ? $"Breakpoint #{hit.BreakpointId}, owned visit {visit}"
        : $"Breakpoint #{hit.BreakpointId}, native hit {hit.HitCount}";
    public IReadOnlyList<TracepointValue> Values { get; } = hit.Values;
    public bool HasValues => Values.Count > 0;
    public bool CanNavigate => Line > 0 && System.IO.Path.IsPathFullyQualified(Path);
}
