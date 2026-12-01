using System.Collections.Specialized;
using System.ComponentModel;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed class WorkspaceProblemsViewModel : ViewModelBase, IDisposable
{
    private readonly MainWindowViewModel _owner;
    private readonly HashSet<DocumentTabViewModel> _documents = [];
    private string _query = string.Empty;
    private WorkspaceProblem? _selected;
    private IReadOnlyList<WorkspaceProblem> _problems = [];
    private IReadOnlyList<WorkspaceProblem> _visible = [];
    private bool _projecting;

    internal WorkspaceProblemsViewModel(MainWindowViewModel owner)
    {
        _owner = owner;
        owner.Documents.CollectionChanged += OnDocumentsChanged;
        SyncDocuments();
        Selected = VisibleProblems.FirstOrDefault();
    }

    public string Query
    {
        get => _query;
        set
        {
            if (SetProperty(ref _query, value ?? string.Empty))
            {
                Filter();
            }
        }
    }

    public IReadOnlyList<WorkspaceProblem> VisibleProblems => _visible;
    public bool HasNoVisibleProblems => _visible.Count == 0;
    public string EmptyMessage => _problems.Count == 0
        ? "No current parse issues. Use F8 in a tab to parse it on demand."
        : "No issues match this filter.";
    public string CountLabel => _visible.Count == _problems.Count
        ? $"{_problems.Count} parse {(_problems.Count == 1 ? "issue" : "issues")}"
        : $"{_visible.Count} of {_problems.Count} parse issues";

    public WorkspaceProblem? Selected
    {
        get => _selected;
        set
        {
            if (!_projecting && (value is null || _visible.Contains(value)) && SetProperty(ref _selected, value))
            {
                OnPropertyChanged(nameof(CanGoTo));
            }
        }
    }

    public bool CanGoTo => _selected is { } problem && Owns(problem);

    internal bool Owns(WorkspaceProblem problem) => _visible.Contains(problem) && IsCurrent(_owner, problem);

    internal static bool IsCurrent(MainWindowViewModel owner, WorkspaceProblem problem) =>
        owner.Documents.Contains(problem.Document) && problem.Revision == problem.Document.TextRevision &&
        problem.Document.ParseFeedbackRevision == problem.Revision && problem.Document.ParseIssues.Contains(problem.Issue);

    private void SyncDocuments()
    {
        foreach (var document in _documents.Except(_owner.Documents))
        {
            document.PropertyChanged -= OnDocumentChanged;
        }
        foreach (var document in _owner.Documents.Except(_documents))
        {
            document.PropertyChanged += OnDocumentChanged;
        }
        _documents.Clear();
        _documents.UnionWith(_owner.Documents);
        Refresh();
    }

    private void OnDocumentsChanged(object? sender, NotifyCollectionChangedEventArgs e) => SyncDocuments();

    private void OnDocumentChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(DocumentTabViewModel.ParseIssues) or nameof(DocumentTabViewModel.Text)
            or nameof(DocumentTabViewModel.SourcePath) or nameof(DocumentTabViewModel.Title))
        {
            Refresh();
        }
    }

    private void Refresh()
    {
        _problems = _owner.Documents.Where(doc => doc.ParseFeedbackRevision == doc.TextRevision)
            .SelectMany(doc => doc.ParseIssues.Select(issue => new WorkspaceProblem(doc, issue, doc.TextRevision))).ToArray();
        Filter();
    }

    private void Filter()
    {
        var terms = Query.Split((char[]?)null, StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        _visible = terms.Length == 0 ? _problems : _problems.Where(problem => terms.All(problem.Matches)).ToArray();
        if (_selected is { } previous)
        {
            _selected = _visible.FirstOrDefault(problem => ReferenceEquals(problem.Document, previous.Document) &&
                ReferenceEquals(problem.Issue, previous.Issue) && problem.Revision == previous.Revision);
        }
        _projecting = true;
        try
        {
            OnPropertyChanged(nameof(VisibleProblems));
            OnPropertyChanged(nameof(Selected));
            OnPropertyChanged(nameof(CanGoTo));
            OnPropertyChanged(nameof(HasNoVisibleProblems));
            OnPropertyChanged(nameof(EmptyMessage));
            OnPropertyChanged(nameof(CountLabel));
        }
        finally
        {
            _projecting = false;
        }
    }

    public void Dispose()
    {
        _owner.Documents.CollectionChanged -= OnDocumentsChanged;
        foreach (var document in _documents)
        {
            document.PropertyChanged -= OnDocumentChanged;
        }
        _documents.Clear();
    }

    public sealed class WorkspaceProblem(DocumentTabViewModel document, ParseIssueViewModel issue, long revision)
    {
        internal DocumentTabViewModel Document { get; } = document;
        internal ParseIssueViewModel Issue { get; } = issue;
        internal long Revision { get; } = revision;
        public string FileName { get; } = document.Title;
        public string FilePath { get; } = document.SourcePath ?? "Unsaved document";
        public string FolderLabel { get; } = document.SourcePath is { } path
            ? Path.GetDirectoryName(path) ?? path : "Unsaved document";
        public string Location => $"{Issue.Line}:{Issue.Column}";
        public string Message => Issue.Message;
        public string AccessibleLabel => $"{FileName}, {FolderLabel}, line {Issue.Line}, column {Issue.Column}: {Message}";

        internal bool Matches(string term) => FileName.Contains(term, StringComparison.OrdinalIgnoreCase) ||
            (Document.SourcePath?.Contains(term, StringComparison.OrdinalIgnoreCase) ?? false) ||
            Message.Contains(term, StringComparison.OrdinalIgnoreCase) || Location.Contains(term, StringComparison.Ordinal);
    }
}
