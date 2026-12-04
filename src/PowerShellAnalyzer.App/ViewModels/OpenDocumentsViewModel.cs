namespace PowerShellAnalyzer.App.ViewModels;

public sealed class OpenDocumentsViewModel : ViewModelBase
{
    public sealed record Row(DocumentTabViewModel Document, string Title, string Location, string Path, string State, long PathRevision)
    {
        public string Label => string.IsNullOrEmpty(State) ? $"{Title}, {Location}" : $"{Title}, {Location}, {State}";
    }

    private readonly Row[] _snapshot;
    private string _query = string.Empty;
    private IReadOnlyList<Row> _matches;
    private Row? _selected;

    internal OpenDocumentsViewModel(IReadOnlyList<DocumentTabViewModel> documents, DocumentTabViewModel? active, string? root)
    {
        _snapshot = documents.Select(document =>
        {
            var path = document.SourcePath;
            var state = new List<string>(4);
            if (ReferenceEquals(document, active)) state.Add("Active");
            if (document.IsPinned) state.Add("Pinned");
            if (document.IsDirty) state.Add("Unsaved");
            if (document.IsPreview) state.Add("Preview");
            return new Row(document, document.Title, DisplayFolder(path, root), path ?? document.Title,
                string.Join("  /  ", state), document.SourcePathRevision);
        }).ToArray();
        _matches = _snapshot;
        _selected = _snapshot.FirstOrDefault();
    }

    public string Query
    {
        get => _query;
        set
        {
            if (!SetProperty(ref _query, value)) return;
            var selected = Selected;
            var terms = value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            Matches = terms.Length == 0 ? _snapshot : _snapshot.Where(row => terms.All(term =>
                row.Title.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                row.Path.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                row.Location.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                row.State.Contains(term, StringComparison.OrdinalIgnoreCase))).ToArray();
            Selected = selected is not null && Matches.Contains(selected) ? selected : Matches.FirstOrDefault();
            OnPropertyChanged(nameof(Summary));
        }
    }

    public IReadOnlyList<Row> Matches
    {
        get => _matches;
        private set => SetProperty(ref _matches, value);
    }

    public Row? Selected
    {
        get => _selected;
        set
        {
            if (SetProperty(ref _selected, value)) OnPropertyChanged(nameof(CanOpen));
        }
    }

    public bool CanOpen => Selected is not null && Matches.Contains(Selected);
    public string Summary => Matches.Count == 0 ? "No matching open documents" : $"{Matches.Count:N0} of {_snapshot.Length:N0} open";

    private static string DisplayFolder(string? path, string? root)
    {
        if (path is null) return "Untitled";
        var directory = System.IO.Path.GetDirectoryName(path);
        if (string.IsNullOrEmpty(directory)) return "Saved file";
        if (!string.IsNullOrEmpty(root))
        {
            var relative = System.IO.Path.GetRelativePath(root, directory);
            if (relative == ".") return "Workspace root";
            if (!System.IO.Path.IsPathRooted(relative) && relative != ".." &&
                !relative.StartsWith(".." + System.IO.Path.DirectorySeparatorChar, StringComparison.Ordinal))
                return relative;
        }
        return directory;
    }
}
