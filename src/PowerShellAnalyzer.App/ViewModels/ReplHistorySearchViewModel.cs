using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

internal sealed class ReplHistorySearchViewModel
{
    private readonly CommandHistoryEntry[] _entries;
    private CommandHistoryEntry[] _matches = [];
    private int _index;

    public ReplHistorySearchViewModel(IEnumerable<CommandHistoryEntry> current, IEnumerable<SavedReplCommand> saved)
    {
        _entries = current.Where(entry => !entry.IsDebugger)
            .Concat(saved.Select(command => new CommandHistoryEntry(command.Text, false, command)))
            .DistinctBy(entry => entry.Text, StringComparer.Ordinal).ToArray();
        Find(string.Empty);
    }

    public CommandHistoryEntry? Selected => _matches.Length == 0 ? null : _matches[_index];
    public bool HasOlderMatch => _index + 1 < _matches.Length;
    public bool HasNewerMatch => _index > 0;

    public string Position => _matches.Length == 0
        ? _entries.Length == 0 ? "No command history yet" : "No matches"
        : $"{_index + 1} of {_matches.Length}";

    public string Preview => Selected?.Text is { } text
        ? text.Length > 640 ? text[..640] + "..." : text
        : string.Empty;

    public void Find(string query)
    {
        _matches = _entries.Where(entry => entry.Text.Contains(query, StringComparison.OrdinalIgnoreCase)).ToArray();
        _index = 0;
    }

    public void Move(int direction)
    {
        if (_matches.Length > 1) _index = Math.Clamp(_index + direction, 0, _matches.Length - 1);
    }
}
