namespace PowerShellAnalyzer.App.ViewModels;

public sealed class DebuggerStopHistoryViewModel : ViewModelBase
{
    private DebuggerStopArchive.RecordedStop? _selectedStop;
    private DebuggerStopArchive.RecordedFrame? _selectedFrame;
    private (DebuggerStopArchive.RecordedStop Stop, DebuggerStopArchive.RecordedFrame Frame)? _baseline;
    private bool _showUnchanged;
    private IReadOnlyList<DebuggerStopComparison.ComparedLocal> _comparison = [];

    internal DebuggerStopHistoryViewModel(IReadOnlyList<DebuggerStopArchive.RecordedStop> stops, string contextLabel)
    {
        Stops = stops;
        ContextLabel = contextLabel;
        _selectedStop = stops.FirstOrDefault();
        _selectedFrame = _selectedStop?.ExecutionFrame;
    }

    public IReadOnlyList<DebuggerStopArchive.RecordedStop> Stops { get; }
    public string ContextLabel { get; }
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
    public string FrameContext => SelectedFrame is { } frame && SelectedStop is { } stop
        ? $"{frame.Role}  /  {frame.Function}  /  {stop.Reason}" : "";
    public string LocalsTitle => SelectedFrame is { IsExecution: false } ? "Caller-frame locals" : "Execution-frame locals";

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
    }

    private void RefreshFrame()
    {
        OnPropertyChanged(nameof(SelectedFrame));
        OnPropertyChanged(nameof(HasNoSource));
        OnPropertyChanged(nameof(FrameContext));
        OnPropertyChanged(nameof(LocalsTitle));
        RefreshComparison();
    }
}
