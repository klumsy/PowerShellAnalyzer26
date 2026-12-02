namespace PowerShellAnalyzer.App.ViewModels;

public sealed class DebuggerStopHistoryViewModel : ViewModelBase
{
    private DebuggerStopArchive.RecordedStop? _selectedStop;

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
        set => SetProperty(ref _selectedStop, value);
    }
}
