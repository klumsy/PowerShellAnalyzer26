namespace PowerShellAnalyzer.App.ViewModels;

internal sealed class CommandHistoryPickerViewModel : ViewModelBase
{
    private readonly IReadOnlyList<CommandHistoryEntry> _history;
    private IReadOnlyList<CommandHistoryEntry> _matches = [];
    private string _query = string.Empty;
    private int _sourceFilter;
    private CommandHistoryEntry? _selected;

    public CommandHistoryPickerViewModel(string runspaceName, IReadOnlyList<CommandHistoryEntry> history)
    {
        RunspaceName = runspaceName;
        _history = history;
        Filter();
    }

    public string RunspaceName { get; }
    public IReadOnlyList<CommandHistoryEntry> Matches => _matches;

    public string Query
    {
        get => _query;
        set { if (SetProperty(ref _query, value ?? string.Empty)) Filter(); }
    }

    public int SourceFilter
    {
        get => _sourceFilter;
        set { if (SetProperty(ref _sourceFilter, value)) Filter(); }
    }

    public CommandHistoryEntry? Selected
    {
        get => _selected;
        set
        {
            if (SetProperty(ref _selected, value)) OnPropertyChanged(nameof(CanRecall));
        }
    }

    public bool CanRecall => Selected is not null;

    public string Status => _history.Count == 0 ? "No commands have been submitted in this runspace."
        : Matches.Count == 0 ? "No history matches the search."
        : $"{Matches.Count} of {_history.Count} recent commands";

    private void Filter()
    {
        _matches = _history.Where(entry =>
            (SourceFilter switch { 1 => !entry.IsDebugger, 2 => entry.IsDebugger, _ => true }) &&
            entry.Text.Contains(Query, StringComparison.OrdinalIgnoreCase)).ToArray();
        OnPropertyChanged(nameof(Matches));
        Selected = _matches.FirstOrDefault();
        OnPropertyChanged(nameof(Status));
    }
}
