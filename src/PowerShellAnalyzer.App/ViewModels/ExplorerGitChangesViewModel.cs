using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed class ExplorerGitChangesViewModel : ViewModelBase
{
    private IReadOnlyList<WorkspaceGitEntry> _entries = [];
    private IReadOnlyList<WorkspaceGitEntry> _rows = [];
    private WorkspaceGitEntry? _selected;
    private string _query = "";
    private string _status = "";
    private ChangeFilter _filter = All;
    private readonly bool _canReadFiles;

    private static readonly ChangeFilter All = new("All changes", _ => true);
    public IReadOnlyList<ChangeFilter> Filters { get; } = [All,
        new("Staged", entry => entry.HasStagedChange),
        new("Working tree", entry => entry.HasWorkingTreeChange && !entry.IsUntracked),
        new("Untracked", entry => entry.IsUntracked),
        new("Conflicts", entry => entry.IsConflict)];

    internal ExplorerGitChangesViewModel(string folder, bool canReadFiles)
    {
        Folder = folder;
        _canReadFiles = canReadFiles;
    }

    public string Folder { get; }
    public string FolderName => Path.GetFileName(Path.TrimEndingDirectorySeparator(Folder)) is { Length: > 0 } name ? name : Folder;
    internal WorkspaceGitStatus? Snapshot { get; private set; }
    public IReadOnlyList<WorkspaceGitEntry> Rows => _rows;
    public string Summary => Snapshot is not { Error: null } || _query.Length == 0 && ReferenceEquals(Filter, All) ? _status :
        $"{_rows.Count:N0} of {_entries.Count:N0} changed paths";
    public string HeadLabel => Snapshot is { Error: null, Head: { } head } ? $"HEAD  {head[..Math.Min(12, head.Length)]}" :
        Snapshot is { Error: null } ? "No HEAD commit yet" : "";
    public bool CanReveal => Selected is { IsDeleted: false };
    public bool CanCompare => _canReadFiles && Snapshot is { Head: not null } status &&
        Selected is { } entry && MainWindowViewModel.HasGitBaselinePath(entry) && !MainWindowViewModel.HasRecreatedGitPath(status, entry);
    public string SelectedDetail => Selected switch
    {
        { OriginalPath: { } original } => $"Previous path: {original}",
        { IsDeleted: true } deleted when Snapshot is { } status && MainWindowViewModel.HasRecreatedGitPath(status, deleted) =>
            "The working tree has this path again. Select its untracked entry to compare.",
        { IsDeleted: true } => "Deleted in the captured Git status",
        { } moved when !MainWindowViewModel.HasGitBaselinePath(moved) => "The previous path is outside this workspace.",
        _ => ""
    };

    public WorkspaceGitEntry? Selected
    {
        get => _selected;
        set
        {
            if (!SetProperty(ref _selected, value)) return;
            NotifySelection();
        }
    }

    public string Query
    {
        get => _query;
        set
        {
            if (SetProperty(ref _query, value)) UpdateRows();
        }
    }

    public ChangeFilter Filter
    {
        get => _filter;
        set
        {
            if (value is not null && SetProperty(ref _filter, value)) UpdateRows();
        }
    }

    internal void Publish(WorkspaceGitStatus? status, string message)
    {
        _status = message;
        if (!ReferenceEquals(Snapshot, status))
        {
            Snapshot = status;
            _entries = status is { Error: null }
                ? status.Entries.OrderBy(entry => entry.Path, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(entry => entry.Path, StringComparer.Ordinal).ToArray()
                : [];
            OnPropertyChanged(nameof(HeadLabel));
            UpdateRows();
            NotifySelection();
        }
        else OnPropertyChanged(nameof(Summary));
    }

    private void UpdateRows()
    {
        var selected = Selected;
        var query = Query.Trim();
        SetProperty(ref _rows, _entries.Where(entry => Filter.Matches(entry) &&
            (query.Length == 0 || entry.Path.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                entry.OriginalPath?.Contains(query, StringComparison.OrdinalIgnoreCase) == true)).ToArray(), nameof(Rows));
        Selected = (selected is null ? null : Rows.FirstOrDefault(entry => entry.Path == selected.Path &&
            entry.IsUntracked == selected.IsUntracked)) ?? Rows.FirstOrDefault();
        OnPropertyChanged(nameof(Summary));
    }

    private void NotifySelection()
    {
        OnPropertyChanged(nameof(CanCompare));
        OnPropertyChanged(nameof(CanReveal));
        OnPropertyChanged(nameof(SelectedDetail));
    }

    public sealed record ChangeFilter(string Title, Func<WorkspaceGitEntry, bool> Matches);
}
