namespace PowerShellAnalyzer.App.ViewModels;

public sealed class DebuggerStopHistoryViewModel : ViewModelBase
{
    private DebuggerStopArchive.RecordedStop? _selectedStop;
    private DebuggerStopArchive.RecordedFrame? _selectedFrame;
    private DebuggerStopArchive.RecordedBreakpointHit? _selectedBreakpointHit;
    private bool _showBreakpointHits;
    private bool _isNavigating;
    private string _navigationStatus = string.Empty;
    private (DebuggerStopArchive.RecordedStop Stop, DebuggerStopArchive.RecordedFrame Frame)? _baseline;
    private bool _showUnchanged;
    private IReadOnlyList<DebuggerStopComparison.ComparedLocal> _comparison = [];

    internal DebuggerStopHistoryViewModel(IReadOnlyList<DebuggerStopArchive.RecordedStop> stops, string contextLabel,
        long? initialBreakpointStopId = null,
        Func<DebuggerStopArchive.RecordedSourceTarget, Func<bool>, CancellationToken, Task<WorkspaceSymbolNavigation?>>? navigate = null)
    {
        Stops = stops;
        ContextLabel = contextLabel;
        Navigate = navigate;
        _selectedStop = initialBreakpointStopId is { } id ? stops.FirstOrDefault(stop => stop.StopId == id) : stops.FirstOrDefault();
        _selectedFrame = _selectedStop?.ExecutionFrame;
        _selectedBreakpointHit = BreakpointHits.FirstOrDefault();
        _showBreakpointHits = initialBreakpointStopId is not null && HasBreakpointHits;
    }

    public IReadOnlyList<DebuggerStopArchive.RecordedStop> Stops { get; }
    public string ContextLabel { get; }
    internal Func<DebuggerStopArchive.RecordedSourceTarget, Func<bool>, CancellationToken, Task<WorkspaceSymbolNavigation?>>? Navigate { get; }
    public string Summary => Stops.FirstOrDefault() is { } latest && latest.Number > Stops.Count
        ? $"{Stops.Count} latest of {latest.Number} stops"
        : $"{Stops.Count} recorded {(Stops.Count == 1 ? "stop" : "stops")}";

    public DebuggerStopArchive.RecordedStop? SelectedStop
    {
        get => _selectedStop;
        set
        {
            if (ReferenceEquals(_selectedStop, value) || value is not null && !Stops.Any(stop => ReferenceEquals(stop, value))) return;
            _selectedStop = value;
            _selectedFrame = value?.ExecutionFrame;
            OnPropertyChanged(nameof(SelectedStop));
            // Changing the items can clear the ComboBox selection; publish the new frame after the items.
            OnPropertyChanged(nameof(Frames));
            OnPropertyChanged(nameof(HasFramePicker));
            OnPropertyChanged(nameof(FrameCountNotice));
            OnPropertyChanged(nameof(BreakpointHits));
            OnPropertyChanged(nameof(HasBreakpointHits));
            OnPropertyChanged(nameof(BreakpointHitSummary));
            if (!HasBreakpointHits) ShowBreakpointHits = false;
            SelectedBreakpointHit = BreakpointHits.FirstOrDefault();
            RefreshFrame();
        }
    }

    public IReadOnlyList<DebuggerStopArchive.RecordedFrame> Frames => SelectedStop?.Frames ?? [];
    public bool HasFramePicker => Frames.Count > 1 || SelectedStop?.OmittedFrames > 0;
    public string FrameCountNotice => SelectedStop?.OmittedFrames is > 0 and var count ? $"+{count} omitted" : "";
    public DebuggerStopArchive.RecordedFrame? SelectedFrame
    {
        get => _selectedFrame;
        set
        {
            if (value is null || ReferenceEquals(_selectedFrame, value) || !Frames.Any(frame => ReferenceEquals(frame, value))) return;
            _selectedFrame = value;
            RefreshFrame();
        }
    }
    public bool HasNoSource => SelectedFrame?.Source is null;
    public bool HasSourceJump => Navigate is not null && SelectedFrame?.JumpTarget is not null;
    public bool CanJumpToSource => HasSourceJump && !_isNavigating;
    public string Status => string.IsNullOrEmpty(_navigationStatus)
        ? "Read-only captures. Comparison matches names, not scopes or live objects." : _navigationStatus;

    internal bool IsNavigating
    {
        get => _isNavigating;
        set
        {
            if (SetProperty(ref _isNavigating, value)) OnPropertyChanged(nameof(CanJumpToSource));
        }
    }

    internal void SetNavigationStatus(string text)
    {
        if (_navigationStatus == text) return;
        _navigationStatus = text;
        OnPropertyChanged(nameof(Status));
    }
    public string FrameContext => SelectedFrame is { } frame && SelectedStop is { } stop
        ? $"{frame.Role}  /  {frame.Function}  /  {stop.Reason}" : "";
    public string LocalsTitle => SelectedFrame is { IsExecution: false } ? "Caller-frame locals" : "Execution-frame locals";

    public IReadOnlyList<DebuggerStopArchive.RecordedBreakpointHit> BreakpointHits => SelectedStop?.BreakpointHits ?? [];
    public bool HasBreakpointHits => BreakpointHits.Count > 0;
    public string BreakpointHitSummary => SelectedStop is { OmittedBreakpointHits: > 0 } stop
        ? $"{BreakpointHits.Count} shown / {stop.OmittedBreakpointHits} omitted" : $"{BreakpointHits.Count} reported";
    public DebuggerStopArchive.RecordedBreakpointHit? SelectedBreakpointHit
    {
        get => _selectedBreakpointHit;
        set
        {
            if (ReferenceEquals(_selectedBreakpointHit, value) || value is not null &&
                !BreakpointHits.Any(hit => ReferenceEquals(hit, value))) return;
            _selectedBreakpointHit = value;
            OnPropertyChanged(nameof(SelectedBreakpointHit));
        }
    }

    public bool ShowBreakpointHits
    {
        get => _showBreakpointHits;
        set
        {
            if (SetProperty(ref _showBreakpointHits, value && HasBreakpointHits)) NotifyDetailsMode();
        }
    }

    public bool ShowLocals => !ShowBreakpointHits && !IsComparing;
    public bool ShowComparison => !ShowBreakpointHits && IsComparing;

    public bool HasBaseline => _baseline is not null;
    public bool CanSetBaseline => SelectedFrame is { HasVerifiedLocals: true } frame &&
        !ReferenceEquals(_baseline?.Frame, frame) &&
        Stops.Any(stop => stop.Frames.Any(other => !ReferenceEquals(frame, other) && other.HasVerifiedLocals));
    public bool IsComparing => _baseline is { } baseline && SelectedFrame is { HasVerifiedLocals: true } frame &&
        !ReferenceEquals(baseline.Frame, frame);
    public string BaselineLabel => _baseline is { } baseline
        ? $"Baseline: {baseline.Stop.Label}" + (baseline.Frame.IsExecution ? "" : $" {baseline.Frame.Ordinal}") : "No baseline";
    public string BaselineDetails => _baseline is { } baseline ? $"{baseline.Stop.Label} {baseline.Frame.Ordinal}\n{baseline.Frame.Details}"
        : "Set a verified frame as the baseline, then select a different recorded frame.";
    public string ComparisonTitle => _baseline is { } baseline && SelectedStop is { } selected
        ? ReferenceEquals(baseline.Stop, selected)
            ? $"{selected.Label}: {baseline.Frame.Ordinal} vs {SelectedFrame?.Ordinal}"
            : $"{baseline.Stop.Label} vs {selected.Label}"
        : "Compare locals";
    public bool HasComparisonFrames => _baseline is { } baseline && SelectedFrame is { } selected &&
        (!baseline.Frame.IsExecution || !selected.IsExecution);
    public string ComparisonFrames => _baseline is { } baseline && SelectedFrame is { } selected
        ? baseline.Frame.PickerLabel == selected.PickerLabel
            ? $"Both selections: {selected.PickerLabel}"
            : $"{baseline.Frame.PickerLabel}  vs  {selected.PickerLabel}"
        : "";
    public string ComparisonSummary
    {
        get
        {
            var differences = _comparison.Count(row => row.IsDifference);
            var unknown = _comparison.Count(row => row.IsUncertain);
            return $"{differences} {(differences == 1 ? "difference" : "differences")}" +
                (unknown == 0 ? "" : $" / {unknown} not compared");
        }
    }
    public IReadOnlyList<DebuggerStopComparison.ComparedLocal> ComparisonRows => ShowUnchanged
        ? _comparison : _comparison.Where(row => row.Result != DebuggerStopComparison.Difference.Same).ToArray();
    public bool HasComparisonRows => _comparison.Any(row => ShowUnchanged || row.Result != DebuggerStopComparison.Difference.Same);
    public string EmptyComparisonMessage => _comparison.Count == 0
        ? "No captured locals in these frames." : "No differences in the recorded values.";

    public bool ShowUnchanged
    {
        get => _showUnchanged;
        set
        {
            if (!SetProperty(ref _showUnchanged, value)) return;
            OnPropertyChanged(nameof(ComparisonRows));
            OnPropertyChanged(nameof(HasComparisonRows));
        }
    }

    internal void SetBaseline()
    {
        if (!CanSetBaseline || SelectedStop is not { } stop || SelectedFrame is not { } frame) return;
        _baseline = (stop, frame);
        ShowBreakpointHits = false;
        RefreshComparison();
    }

    internal void ClearBaseline()
    {
        _baseline = null;
        RefreshComparison();
    }

    private void RefreshComparison()
    {
        _comparison = IsComparing && _baseline is { } baseline ? DebuggerStopComparison.Compare(baseline.Frame, SelectedFrame!) : [];
        OnPropertyChanged(nameof(HasBaseline));
        OnPropertyChanged(nameof(CanSetBaseline));
        OnPropertyChanged(nameof(IsComparing));
        OnPropertyChanged(nameof(BaselineLabel));
        OnPropertyChanged(nameof(BaselineDetails));
        OnPropertyChanged(nameof(ComparisonTitle));
        OnPropertyChanged(nameof(HasComparisonFrames));
        OnPropertyChanged(nameof(ComparisonFrames));
        OnPropertyChanged(nameof(ComparisonSummary));
        OnPropertyChanged(nameof(ComparisonRows));
        OnPropertyChanged(nameof(HasComparisonRows));
        OnPropertyChanged(nameof(EmptyComparisonMessage));
        NotifyDetailsMode();
    }

    private void NotifyDetailsMode()
    {
        OnPropertyChanged(nameof(ShowLocals));
        OnPropertyChanged(nameof(ShowComparison));
    }

    private void RefreshFrame()
    {
        SetNavigationStatus(string.Empty);
        OnPropertyChanged(nameof(SelectedFrame));
        OnPropertyChanged(nameof(HasNoSource));
        OnPropertyChanged(nameof(HasSourceJump));
        OnPropertyChanged(nameof(CanJumpToSource));
        OnPropertyChanged(nameof(FrameContext));
        OnPropertyChanged(nameof(LocalsTitle));
        RefreshComparison();
    }
}
