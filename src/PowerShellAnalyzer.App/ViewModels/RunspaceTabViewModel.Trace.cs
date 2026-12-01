using System.Collections.ObjectModel;
using System.Globalization;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class RunspaceTabViewModel
{
    private readonly TraceCaptureList _traceCaptures = new();
    public ReadOnlyObservableCollection<TracepointHitViewModel> TraceCaptures => _traceCaptures.All;
    public ReadOnlyObservableCollection<TracepointHitViewModel> VisibleTraceCaptures => _traceCaptures.Visible;
    public bool HasTraceFilterText => TraceFilter.Length != 0;
    public bool HasNoTraceMatches => VisibleTraceCaptures.Count == 0 && HasTraceCaptures;
    public string TraceFilter
    {
        get => _traceCaptures.Filter;
        set
        {
            if (!_traceCaptures.SetFilter(value))
            {
                return;
            }

            if (SelectedTraceCapture is { } selected && !VisibleTraceCaptures.Contains(selected))
            {
                SelectedTraceCapture = null;
            }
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
    public string TraceSummary => _traceCaptures.IsFiltered
        ? $"{VisibleTraceCaptures.Count} of {TraceCaptures.Count} captures shown"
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
        var row = _traceCaptures.Append(trace);
        if (!_traceCaptures.IsFiltered && TraceCaptures.Count == 1)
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
        _traceCaptures.Clear();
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
