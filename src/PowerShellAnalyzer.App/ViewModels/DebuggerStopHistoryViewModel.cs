namespace PowerShellAnalyzer.App.ViewModels;

public sealed class DebuggerStopHistoryViewModel : ViewModelBase
{
    private DebuggerStopArchive.RecordedStop? _selectedStop;
    private DebuggerStopArchive.RecordedStop? _baseline;
    private bool _showUnchanged;
    private IReadOnlyList<DebuggerStopComparison.ComparedLocal> _comparison = [];

    internal DebuggerStopHistoryViewModel(IReadOnlyList<DebuggerStopArchive.RecordedStop> stops, string contextLabel)
    {
        Stops = stops;
        ContextLabel = contextLabel;
        _selectedStop = stops.FirstOrDefault();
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
            if (SetProperty(ref _selectedStop, value)) RefreshComparison();
        }
    }

    public bool HasBaseline => _baseline is not null;
    public bool CanSetBaseline => SelectedStop is { HasVerifiedLocals: true } stop &&
        !ReferenceEquals(_baseline, stop) && Stops.Any(other => !ReferenceEquals(other, stop) && other.HasVerifiedLocals);
    public bool IsComparing => _baseline is not null && SelectedStop is { HasVerifiedLocals: true } stop &&
        !ReferenceEquals(_baseline, stop);
    public string BaselineLabel => _baseline is { } baseline ? $"Baseline: {baseline.Label}" : "No baseline";
    public string BaselineDetails => _baseline is { } baseline ? $"{baseline.Label}\n{baseline.Function}\n{baseline.Location}"
        : "Set a verified stop as the baseline, then select a different stop.";
    public string ComparisonTitle => _baseline is { } baseline && SelectedStop is { } selected
        ? $"{baseline.Label} vs {selected.Label}" : "Compare locals";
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
        ? "No captured locals in these stops." : "No differences in the recorded values.";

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
        if (!CanSetBaseline) return;
        _baseline = SelectedStop;
        RefreshComparison();
    }

    internal void ClearBaseline()
    {
        _baseline = null;
        RefreshComparison();
    }

    private void RefreshComparison()
    {
        _comparison = IsComparing ? DebuggerStopComparison.Compare(_baseline!, SelectedStop!) : [];
        OnPropertyChanged(string.Empty);
    }
}
