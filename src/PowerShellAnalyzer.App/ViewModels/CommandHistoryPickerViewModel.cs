using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

internal sealed class CommandHistoryPickerViewModel : ViewModelBase
{
    private readonly IReadOnlyList<CommandHistoryEntry> _history;
    private readonly IReadOnlyList<CommandHistoryEntry> _saved;
    private IReadOnlyList<CommandHistoryEntry> _matches = [];
    private string _query = string.Empty;
    private int _sourceFilter;
    private CommandHistoryEntry? _selected;

    public CommandHistoryPickerViewModel(string runspaceName, IReadOnlyList<CommandHistoryEntry> history,
        IReadOnlyList<SavedReplCommand>? saved = null)
    {
        RunspaceName = runspaceName;
        _history = history;
        _saved = saved?.Select(command => new CommandHistoryEntry(command.Text, false, command)).ToArray() ?? [];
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

    public string Status => SourceFilter == 3 ? _saved.Count == 0 ? "No commands are saved in this profile."
        : $"{Matches.Count} of {_saved.Count} saved commands"
        : _history.Count == 0 ? "No commands have been submitted in this runspace."
        : Matches.Count == 0 ? "No history matches the search." : $"{Matches.Count} of {_history.Count} recent commands";

    private void Filter()
    {
        _matches = (SourceFilter == 3 ? _saved : _history).Where(entry =>
            (SourceFilter switch { 1 => !entry.IsDebugger, 2 => entry.IsDebugger, _ => true }) &&
            entry.Text.Contains(Query, StringComparison.OrdinalIgnoreCase)).ToArray();
        OnPropertyChanged(nameof(Matches));
        Selected = _matches.FirstOrDefault();
        OnPropertyChanged(nameof(Status));
    }
}
