using CommunityToolkit.Mvvm.ComponentModel;

namespace PowerShellAnalyzer.App.ViewModels;

internal sealed class HistoryScriptBuilderViewModel : ViewModelBase
{
    private const int MaxDraftLength = 128 * 1024;
    private static readonly string Separator = Environment.NewLine + Environment.NewLine;
    private readonly HistoryScriptRow[] _rows;
    private IReadOnlyList<HistoryScriptRow> _visibleRows;
    private string _query = "";
    private string _draft = "";
    private string _status = "";

    public HistoryScriptBuilderViewModel(RunspaceTabViewModel runspace)
    {
        RunspaceName = runspace.Name;
        _rows = runspace.CaptureCommandHistory().Reverse().Where(entry => !entry.IsDebugger)
            .Select((entry, index) => new HistoryScriptRow(index + 1, entry, UpdateDraft)).ToArray();
        _visibleRows = _rows;
        UpdateDraft();
    }

    public string RunspaceName { get; }
    public IReadOnlyList<HistoryScriptRow> VisibleRows => _visibleRows;
    public string Draft => _draft;
    public string Status => _status;
    public bool CanCreate => Draft.Length != 0;

    public string Query
    {
        get => _query;
        set
        {
            if (!SetProperty(ref _query, value ?? ""))
                return;
            _visibleRows = _rows.Where(row => row.Text.Contains(_query, StringComparison.OrdinalIgnoreCase)).ToArray();
            OnPropertyChanged(nameof(VisibleRows));
        }
    }

    private void UpdateDraft()
    {
        var selected = _rows.Where(row => row.Included).ToArray();
        var length = selected.Length == 0 ? 0 : selected.Sum(row => row.Text.Length) +
            (selected.Length - 1) * Separator.Length + Environment.NewLine.Length;
        SetProperty(ref _draft, length is > 0 and <= MaxDraftLength
            ? string.Join(Separator, selected.Select(row => row.Text)) + Environment.NewLine : "", nameof(Draft));
        SetProperty(ref _status, (selected.Length, _rows.Length) switch
        {
            (_, 0) => "No Console commands in this runspace's history.",
            (0, _) => "Check the commands you want to keep. Nothing is selected.",
            _ when length > MaxDraftLength => $"Draft exceeds {MaxDraftLength:N0} characters. Uncheck some commands.",
            (1, _) => "1 command selected",
            (var count, _) => $"{count} commands selected (oldest to newest)"
        }, nameof(Status));
        OnPropertyChanged(nameof(CanCreate));
    }
}

internal sealed class HistoryScriptRow(int number, CommandHistoryEntry entry, Action selectionChanged) : ObservableObject
{
    private bool _included;

    public int Number { get; } = number;
    public string Text => entry.Text;
    public string Preview => entry.Preview;
    public string AccessibleLabel => $"Include command {Number}: {Preview}";
    public bool Included
    {
        get => _included;
        set
        {
            if (SetProperty(ref _included, value))
                selectionChanged();
        }
    }
}
