using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed class DebuggerStopHistoryViewModel : ViewModelBase
{
    private DebuggerStopArchive.RecordedStop? _selectedStop;
    private RunFilter _selectedRun;
    private IReadOnlyList<DebuggerStopArchive.RecordedStop> _visibleStops;
    private DebuggerStopArchive.RecordedFrame? _selectedFrame;
    private DebuggerStopArchive.RecordedBreakpointHit? _selectedBreakpointHit;
    private DebuggerStopArchive.RecordedLocal? _selectedLocal;
    private DebuggerStopArchive.RecordedLocal? _viewedLocal;
    private bool _showBreakpointHits;
    private bool _isNavigating;
    private string _navigationStatus = string.Empty;
    private (DebuggerStopArchive.RecordedStop Stop, DebuggerStopArchive.RecordedFrame Frame)? _baseline;
    private bool _showUnchanged;
    private IReadOnlyList<DebuggerStopComparison.ComparedLocal> _comparison = [];
    private DebuggerStopComparison.ComparedLocal? _selectedComparisonRow;
    private DebuggerStopComparison.ComparedLocal? _comparedStructure;

    internal DebuggerStopHistoryViewModel(IReadOnlyList<DebuggerStopArchive.RecordedStop> stops, string contextLabel,
        long? initialBreakpointStopId = null,
        Func<DebuggerStopArchive.RecordedSourceTarget, Func<bool>, CancellationToken, Task<WorkspaceSymbolNavigation?>>? navigate = null,
        bool isSingleSnapshot = false)
    {
        Stops = stops;
        _visibleStops = stops;
        _selectedRun = new(null, "All runs");
        Runs = [_selectedRun, .. stops.Select(stop => stop.RunNumber).Distinct().Select(number => new RunFilter(number, $"Run {number}"))];
        ContextLabel = contextLabel;
        IsSingleSnapshot = isSingleSnapshot;
        Navigate = navigate;
        _selectedStop = initialBreakpointStopId is { } id ? stops.FirstOrDefault(stop => stop.StopId == id) : stops.FirstOrDefault();
        _selectedFrame = _selectedStop?.ExecutionFrame;
        _selectedBreakpointHit = BreakpointHits.FirstOrDefault();
        _showBreakpointHits = initialBreakpointStopId is not null && HasBreakpointHits;
    }

    public IReadOnlyList<DebuggerStopArchive.RecordedStop> Stops { get; }
    public IReadOnlyList<DebuggerStopArchive.RecordedStop> VisibleStops => _visibleStops;
    public IReadOnlyList<RunFilter> Runs { get; }
    public bool HasMultipleRuns => Runs.Count > 2;
    public RunFilter SelectedRun
    {
        get => _selectedRun;
        set
        {
            if (value is null || !Runs.Any(run => ReferenceEquals(run, value)) || !SetProperty(ref _selectedRun, value)) return;
            _visibleStops = value.RunNumber is { } number ? Stops.Where(stop => stop.RunNumber == number).ToArray() : Stops;
            if (!_visibleStops.Any(stop => ReferenceEquals(stop, _selectedStop))) SelectedStop = _visibleStops.FirstOrDefault();
            OnPropertyChanged(nameof(VisibleStops));
            OnPropertyChanged(nameof(Summary));
        }
    }
    public string ContextLabel { get; }
    public bool IsSingleSnapshot { get; }
    public string Heading => IsSingleSnapshot ? "Stop snapshot" : "Stop history";
    public string WindowTitle => IsSingleSnapshot ? "Debugger Stop Snapshot" : "Debugger Stop History";
    internal Func<DebuggerStopArchive.RecordedSourceTarget, Func<bool>, CancellationToken, Task<WorkspaceSymbolNavigation?>>? Navigate { get; }
    public string Summary => IsSingleSnapshot && SelectedStop is { } snapshot ? $"{snapshot.Label}  /  {snapshot.TimestampLabel}"
        : SelectedRun.RunNumber is not null
        ? $"{VisibleStops.Count} retained {(VisibleStops.Count == 1 ? "stop" : "stops")}"
        : Stops.FirstOrDefault() is { } latest && latest.Number > Stops.Count
        ? $"{Stops.Count} latest of {latest.Number} stops"
        : $"{Stops.Count} recorded {(Stops.Count == 1 ? "stop" : "stops")}";

    public DebuggerStopArchive.RecordedStop? SelectedStop
    {
        get => _selectedStop;
        set
        {
            if (ReferenceEquals(_selectedStop, value) || value is not null && !_visibleStops.Any(stop => ReferenceEquals(stop, value))) return;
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
    public string Status => IsSingleSnapshot ? "Read-only capture. Does not follow live execution or change the selected runspace."
        : string.IsNullOrEmpty(_navigationStatus) ? "Read-only captures. Comparison matches names, not scopes or live objects." : _navigationStatus;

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
        ? (HasMultipleRuns ? $"{stop.RunLabel}  /  " : "") + $"{frame.Role}  /  {frame.Function}  /  {stop.Reason}" : "";
    public string LocalsTitle => SelectedFrame is { IsExecution: false } ? "Caller-frame locals" : "Execution-frame locals";
    public string LocalsHeading => _viewedLocal is { } local ? $"${local.Name}" : LocalsTitle;
    public string LocalsDetail => ViewedStructure is { } structure
        ? structure.IsShapeComplete ? structure.Summary : "Partial capture"
        : SelectedFrame?.LocalsNotice ?? "";
    public bool ShowMembers => _viewedLocal is not null;
    public bool OfferViewMembers => !ShowMembers && SelectedFrame?.Locals.Any(local => local.Structure is not null) == true;
    public bool HasNoMembers => ViewedStructure is { Members.Count: 0 };
    public DebugCapturedLocalStructure? ViewedStructure => _viewedLocal?.Structure;
    public bool CanViewMembers => ShowLocals && _viewedLocal is null && SelectedLocal?.Structure is not null;

    public DebuggerStopArchive.RecordedLocal? SelectedLocal
    {
        get => _selectedLocal;
        set
        {
            if (value is not null && SelectedFrame?.Locals.Any(local => ReferenceEquals(local, value)) != true) return;
            if (ReferenceEquals(_selectedLocal, value)) return;
            _selectedLocal = value;
            OnPropertyChanged(nameof(SelectedLocal));
            OnPropertyChanged(nameof(CanViewMembers));
        }
    }

    internal bool OpenMembers()
    {
        if (!CanViewMembers) return false;
        _viewedLocal = SelectedLocal;
        NotifyMembers();
        return true;
    }

    internal bool CloseMembers()
    {
        if (_viewedLocal is null) return false;
        _viewedLocal = null;
        NotifyMembers();
        return true;
    }

    private void NotifyMembers()
    {
        OnPropertyChanged(nameof(ViewedStructure));
        OnPropertyChanged(nameof(HasNoMembers));
        OnPropertyChanged(nameof(LocalsHeading));
        OnPropertyChanged(nameof(LocalsDetail));
        OnPropertyChanged(nameof(ShowMembers));
        OnPropertyChanged(nameof(OfferViewMembers));
        OnPropertyChanged(nameof(CanViewMembers));
    }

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
        ? $"Baseline: {CaptureLabel(baseline.Stop)}" + (baseline.Frame.IsExecution ? "" : $" {baseline.Frame.Ordinal}") : "No baseline";
    public string BaselineDetails => _baseline is { } baseline ? $"{CaptureLabel(baseline.Stop)} {baseline.Frame.Ordinal}\n{baseline.Frame.Details}"
        : "Set a verified frame as the baseline, then select a different recorded frame.";
    public string ComparisonTitle => _baseline is { } baseline && SelectedStop is { } selected
        ? ReferenceEquals(baseline.Stop, selected)
            ? $"{CaptureLabel(selected)}: {baseline.Frame.Ordinal} vs {SelectedFrame?.Ordinal}"
            : $"{CaptureLabel(baseline.Stop)} vs {CaptureLabel(selected)}"
        : "Compare locals";

    public string ComparisonHeading => _comparedStructure is { } row ? "$" + row.Name + " members" : ComparisonTitle;
    public bool ShowMemberDifferences => _comparedStructure is not null;
    public bool OfferCompareMembers => ShowComparison && !ShowMemberDifferences && _comparison.Any(row => row.Members is not null);
    public bool CanCompareMembers => OfferCompareMembers && SelectedComparisonRow?.Members is not null;

    public DebuggerStopComparison.ComparedLocal? SelectedComparisonRow
    {
        get => _selectedComparisonRow;
        set
        {
            if (value is not null && !CurrentComparison.Any(row => ReferenceEquals(row, value))) return;
            if (SetProperty(ref _selectedComparisonRow, value)) OnPropertyChanged(nameof(CanCompareMembers));
        }
    }

    internal bool OpenMemberDifferences()
    {
        if (!CanCompareMembers) return false;
        _comparedStructure = SelectedComparisonRow;
        SelectedComparisonRow = null;
        NotifyComparisonRows();
        return true;
    }

    internal DebuggerStopComparison.ComparedLocal? CloseMemberDifferences()
    {
        if (_comparedStructure is not { } structure) return null;
        _comparedStructure = null;
        SelectedComparisonRow = null;
        NotifyComparisonRows();
        return structure;
    }

    private string CaptureLabel(DebuggerStopArchive.RecordedStop stop) => HasMultipleRuns ? $"{stop.RunLabel} / {stop.Label}" : stop.Label;

    public sealed record RunFilter(long? RunNumber, string Label);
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
            var differences = CurrentComparison.Count(row => row.IsDifference);
            var unknown = CurrentComparison.Count(row => row.IsUncertain);
            return $"{differences} {(differences == 1 ? "difference" : "differences")}" +
                (unknown == 0 ? "" : $" / {unknown} not compared");
        }
    }
    private IReadOnlyList<DebuggerStopComparison.ComparedLocal> CurrentComparison => _comparedStructure?.Members ?? _comparison;
    public IReadOnlyList<DebuggerStopComparison.ComparedLocal> ComparisonRows => ShowUnchanged
        ? CurrentComparison : CurrentComparison.Where(row => row.Result != DebuggerStopComparison.Difference.Same).ToArray();
    public bool HasComparisonRows => CurrentComparison.Any(row => ShowUnchanged || row.Result != DebuggerStopComparison.Difference.Same);
    public string EmptyComparisonMessage => CurrentComparison.Count == 0
        ? ShowMemberDifferences ? "No recorded members to compare." : "No captured locals in these frames."
        : "No differences in the recorded values.";

    public bool ShowUnchanged
    {
        get => _showUnchanged;
        set
        {
            if (!SetProperty(ref _showUnchanged, value)) return;
            if (!value && SelectedComparisonRow?.Result == DebuggerStopComparison.Difference.Same) SelectedComparisonRow = null;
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
        _comparedStructure = null;
        SelectedComparisonRow = null;
        _comparison = IsComparing && _baseline is { } baseline ? DebuggerStopComparison.Compare(baseline.Frame, SelectedFrame!) : [];
        OnPropertyChanged(nameof(HasBaseline));
        OnPropertyChanged(nameof(CanSetBaseline));
        OnPropertyChanged(nameof(IsComparing));
        OnPropertyChanged(nameof(BaselineLabel));
        OnPropertyChanged(nameof(BaselineDetails));
        OnPropertyChanged(nameof(ComparisonTitle));
        OnPropertyChanged(nameof(HasComparisonFrames));
        OnPropertyChanged(nameof(ComparisonFrames));
        NotifyComparisonRows();
        NotifyDetailsMode();
    }

    private void NotifyComparisonRows()
    {
        OnPropertyChanged(nameof(ComparisonHeading));
        OnPropertyChanged(nameof(ShowMemberDifferences));
        OnPropertyChanged(nameof(OfferCompareMembers));
        OnPropertyChanged(nameof(CanCompareMembers));
        OnPropertyChanged(nameof(ComparisonSummary));
        OnPropertyChanged(nameof(ComparisonRows));
        OnPropertyChanged(nameof(HasComparisonRows));
        OnPropertyChanged(nameof(EmptyComparisonMessage));
    }

    private void NotifyDetailsMode()
    {
        if (!ShowLocals) CloseMembers();
        if (!ShowComparison) CloseMemberDifferences();
        OnPropertyChanged(nameof(ShowLocals));
        OnPropertyChanged(nameof(ShowComparison));
        OnPropertyChanged(nameof(CanViewMembers));
        OnPropertyChanged(nameof(OfferCompareMembers));
        OnPropertyChanged(nameof(CanCompareMembers));
    }

    private void RefreshFrame()
    {
        CloseMembers();
        SelectedLocal = null;
        SetNavigationStatus(string.Empty);
        OnPropertyChanged(nameof(SelectedFrame));
        OnPropertyChanged(nameof(HasNoSource));
        OnPropertyChanged(nameof(HasSourceJump));
        OnPropertyChanged(nameof(CanJumpToSource));
        OnPropertyChanged(nameof(FrameContext));
        OnPropertyChanged(nameof(LocalsTitle));
        OnPropertyChanged(nameof(LocalsHeading));
        OnPropertyChanged(nameof(LocalsDetail));
        OnPropertyChanged(nameof(OfferViewMembers));
        RefreshComparison();
    }
}
