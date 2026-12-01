namespace PowerShellAnalyzer.App.ViewModels;

public sealed class OwnedStopHistoryViewModel : ViewModelBase
{
    private OwnedScriptDebuggerViewModel.RecordedStop? _selectedStop;

    internal OwnedStopHistoryViewModel(IReadOnlyList<OwnedScriptDebuggerViewModel.RecordedStop> stops)
    {
        Stops = stops;
        _selectedStop = stops.FirstOrDefault();
    }

    public IReadOnlyList<OwnedScriptDebuggerViewModel.RecordedStop> Stops { get; }
    public string Summary => Stops.FirstOrDefault() is { } latest && latest.Number > Stops.Count
        ? $"{Stops.Count} latest of {latest.Number} stops"
        : $"{Stops.Count} recorded {(Stops.Count == 1 ? "stop" : "stops")}";

    public OwnedScriptDebuggerViewModel.RecordedStop? SelectedStop
    {
        get => _selectedStop;
        set => SetProperty(ref _selectedStop, value);
    }
}
