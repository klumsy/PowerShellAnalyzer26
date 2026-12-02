using System.Collections.Specialized;
using System.ComponentModel;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed class WorkspaceProblemsViewModel : ViewModelBase, IDisposable
{
    private readonly MainWindowViewModel _owner;
    private readonly HashSet<DocumentTabViewModel> _documents = [];
    private readonly CancellationTokenSource _lifetime = new();
    private CancellationTokenSource? _pendingScan;
    private MainWindowViewModel.WorkspaceProblemScope? _scope;
    private IReadOnlyList<ScanFile> _scannedFiles = [];
    private string _scanStatus = string.Empty;
    private bool _navigating;
    private bool _disposed;
    private string _query = string.Empty;
    private WorkspaceProblem? _selected;
    private IReadOnlyList<WorkspaceProblem> _problems = [];
    private IReadOnlyList<WorkspaceProblem> _visible = [];
    private bool _projecting;

    internal WorkspaceProblemsViewModel(MainWindowViewModel owner)
    {
        _owner = owner;
        owner.Documents.CollectionChanged += OnDocumentsChanged;
        owner.PropertyChanged += OnOwnerChanged;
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
    public string EmptyMessage => _pendingScan is not null ? "Checking PowerShell sources..." : _problems.Count != 0
        ? "No issues match this filter."
        : _scope is not null ? "No current issues in the sources checked."
        : "No current tab issues. Use F8 to parse the active tab.";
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

    public bool CanGoTo => !_navigating && _selected is { } problem && Owns(problem);

    public bool CanScanFolder => !_disposed && !_navigating && _owner.CanOpenWorkspaceQuickOpen;
    public string ScanButtonLabel => _pendingScan is null ? "Scan Folder" : "Cancel Scan";
    public bool HasScanStatus => ScanStatus.Length > 0;
    public string ScanStatus
    {
        get => _scanStatus;
        private set
        {
            if (SetProperty(ref _scanStatus, value))
                OnPropertyChanged(nameof(HasScanStatus));
        }
    }

    internal bool Owns(WorkspaceProblem problem) => !_disposed && _visible.Contains(problem) && IsCurrent(problem);

    internal async Task ScanOrCancelAsync()
    {
        if (_pendingScan is { } running)
        {
            _pendingScan = null;
            running.Cancel();
            ScanStatus = "Folder scan canceled.";
            OnScanStateChanged();
            return;
        }
        if (!CanScanFolder || _owner.CaptureWorkspaceProblemScope() is not { } scope)
            return;

        using var request = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _pendingScan = request;
        _scope = null;
        _scannedFiles = [];
        var drafts = new Dictionary<WorkspaceSymbolBuffer, DraftStamp>(ReferenceEqualityComparer.Instance);
        foreach (var document in _owner.Documents)
        {
            var buffer = new WorkspaceSymbolBuffer(document.Title, document.SourcePath, document.Text,
                ReferenceEquals(document, _owner.SelectedDocument));
            drafts.Add(buffer, new(document, document.TextRevision, document.SourcePathRevision));
        }
        ScanStatus = "Scanning folder without running scripts...";
        OnScanStateChanged();
        Refresh();

        try
        {
            var result = await _owner.ScanWorkspaceProblemsAsync(scope, drafts.Keys.ToArray(), request.Token);
            if (_disposed || !ReferenceEquals(_pendingScan, request) || !scope.IsCurrent())
                return;

            _scope = scope;
            _scannedFiles = result.Reports.Select(report => new ScanFile(report,
                report.Source.Buffer is { } buffer ? drafts[buffer] : null)).ToArray();
            var refreshed = _scannedFiles.Count(file => file.Draft is { } draft && !draft.IsCurrent(_owner));
            ScanStatus = $"Checked {result.ParsedSources} sources." +
                (result.SyntaxOnlySources == 0 ? "" : $" {result.SyntaxOnlySources} syntax-only (dependencies not resolved).") +
                (result.SkippedByParser == 0 ? "" : $" {result.SkippedByParser} skipped (parser context required).") +
                (result.UnreadableSources == 0 ? "" : $" {result.UnreadableSources} unreadable.") +
                (result.LimitReached ? " Scan limit reached." : "") +
                (refreshed == 0 ? "" : " Some drafts changed. Scan again for their latest issues.");
            Refresh();
            Selected ??= VisibleProblems.FirstOrDefault();
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested)
        {
        }
        catch (Exception error)
        {
            if (!_disposed && ReferenceEquals(_pendingScan, request) && scope.IsCurrent())
                ScanStatus = $"Could not scan folder: {error.Message}";
        }
        finally
        {
            if (ReferenceEquals(_pendingScan, request))
            {
                _pendingScan = null;
                if (!scope.IsCurrent() && !_disposed)
                    ScanStatus = "The folder changed. Scan again.";
                OnScanStateChanged();
            }
        }
    }

    internal async Task<ProblemNavigation?> NavigateAsync(WorkspaceProblem problem)
    {
        if (_navigating || !Owns(problem))
            return null;
        Selected = problem;
        var origin = _owner.CaptureSourceNavigationPoint();
        if (problem.Scan is not { } scan)
            return new(problem.Document!, problem.Issue, origin);

        if (scan.Draft is { } draft)
        {
            draft.Document.KeepOpen();
            _owner.ApplyWorkspaceProblemFeedback(draft.Document, scan.Report.Parse, scan.Issues);
            return new(draft.Document, problem.Issue, origin);
        }
        if (_scope is not { } scope)
            return null;

        _navigating = true;
        OnScanStateChanged();
        ProblemNavigation? navigation = null;
        try
        {
            var opened = await _owner.OpenVerifiedProblemSourceAsync(scope, scan.Report.Source,
                () => Owns(problem) && ReferenceEquals(Selected, problem), document =>
                {
                    _owner.ApplyWorkspaceProblemFeedback(document, scan.Report.Parse, scan.Issues);
                    navigation = new(document, problem.Issue, origin);
                }, _lifetime.Token);
            if (!opened && !_disposed && ReferenceEquals(Selected, problem))
            {
                ScanStatus = "The source changed or is unavailable. Scan again before navigating.";
                _scannedFiles = _scannedFiles.Where(file => !ReferenceEquals(file, scan)).ToArray();
                Refresh();
            }
            return opened && !_disposed ? navigation : null;
        }
        catch (OperationCanceledException) when (_disposed)
        {
            return null;
        }
        finally
        {
            _navigating = false;
            if (!_disposed)
                OnScanStateChanged();
        }
    }

    private void OnScanStateChanged()
    {
        OnPropertyChanged(nameof(CanScanFolder));
        OnPropertyChanged(nameof(ScanButtonLabel));
        OnPropertyChanged(nameof(CanGoTo));
        OnPropertyChanged(nameof(EmptyMessage));
    }

    private void OnOwnerChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(MainWindowViewModel.WorkspaceFolderPath))
            return;

        var pending = _pendingScan;
        _pendingScan = null;
        pending?.Cancel();
        _scope = null;
        _scannedFiles = [];
        ScanStatus = "The folder changed. Scan again.";
        OnScanStateChanged();
        Refresh();
    }

    private bool IsCurrent(WorkspaceProblem problem)
    {
        if (problem.Scan is not { } scan)
        {
            return problem.Document is { } document && _owner.Documents.Contains(document) &&
                problem.Revision == document.TextRevision && document.ParseFeedbackRevision == problem.Revision &&
                document.ParseIssues.Contains(problem.Issue);
        }
        return _scope?.IsCurrent() == true && IsVisibleScanFile(scan);
    }

    private bool IsVisibleScanFile(ScanFile file) => file.Draft is { } draft
        ? draft.IsCurrent(_owner) && !(draft.Document.ParseIssues.Count > 0 &&
            draft.Document.ParseFeedbackRevision == draft.TextRevision)
        : file.Report.Source.Path is { } path && !_owner.HasOpenProblemPath(path);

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
        var live = _owner.Documents.Where(doc => doc.ParseFeedbackRevision == doc.TextRevision)
            .SelectMany(doc => doc.ParseIssues.Select(issue => new WorkspaceProblem(doc, issue, doc.TextRevision)));
        _problems = _scope?.IsCurrent() == true
            ? live.Concat(_scannedFiles.Where(IsVisibleScanFile).SelectMany(file => file.Problems)).ToArray()
            : live.ToArray();
        Filter();
    }

    private void Filter()
    {
        var terms = Query.Split((char[]?)null, StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        _visible = terms.Length == 0 ? _problems : _problems.Where(problem => terms.All(problem.Matches)).ToArray();
        if (_selected is { } previous)
        {
            _selected = _visible.FirstOrDefault(problem => ReferenceEquals(problem.Document, previous.Document) &&
                ReferenceEquals(problem.Issue, previous.Issue) && problem.Revision == previous.Revision &&
                ReferenceEquals(problem.Scan, previous.Scan));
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
        if (_disposed) return;
        _disposed = true;
        _lifetime.Cancel();
        _lifetime.Dispose();
        _owner.Documents.CollectionChanged -= OnDocumentsChanged;
        _owner.PropertyChanged -= OnOwnerChanged;
        foreach (var document in _documents)
        {
            document.PropertyChanged -= OnDocumentChanged;
        }
        _documents.Clear();
    }

    internal sealed record DraftStamp(DocumentTabViewModel Document, long TextRevision, long PathRevision)
    {
        internal bool IsCurrent(MainWindowViewModel owner) => owner.Documents.Contains(Document) &&
            Document.TextRevision == TextRevision && Document.SourcePathRevision == PathRevision;
    }

    internal sealed class ScanFile
    {
        internal ScanFile(WorkspaceDiagnosticReport report, DraftStamp? draft)
        {
            Report = report;
            Draft = draft;
            Issues = report.Parse.Issues.Select(issue => new ParseIssueViewModel(issue)).ToArray();
            Problems = Issues.Select(issue => new WorkspaceProblem(draft?.Document, issue, draft?.TextRevision ?? 0, this)).ToArray();
        }

        internal WorkspaceDiagnosticReport Report { get; }
        internal DraftStamp? Draft { get; }
        internal ParseIssueViewModel[] Issues { get; }
        internal WorkspaceProblem[] Problems { get; }
    }

    internal sealed class ProblemNavigation(DocumentTabViewModel document, ParseIssueViewModel issue,
        MainWindowViewModel.SourceNavigationPoint? origin)
    {
        internal DocumentTabViewModel Document { get; } = document;
        internal ParseIssueViewModel Issue { get; } = issue;
        internal MainWindowViewModel.SourceNavigationPoint? Origin { get; } = origin;
        private long TextRevision { get; } = document.TextRevision;
        private long PathRevision { get; } = document.SourcePathRevision;

        internal bool IsCurrent(MainWindowViewModel owner) => owner.Documents.Contains(Document) &&
            TextRevision == Document.TextRevision && PathRevision == Document.SourcePathRevision &&
            Document.ParseFeedbackRevision == TextRevision && Document.ParseIssues.Contains(Issue);
    }

    public sealed class WorkspaceProblem
    {
        internal WorkspaceProblem(DocumentTabViewModel? document, ParseIssueViewModel issue, long revision, ScanFile? scan = null)
        {
            Document = document;
            Issue = issue;
            Revision = revision;
            Scan = scan;
            var path = document?.SourcePath ?? scan?.Report.Source.Path;
            FileName = document?.Title ?? Path.GetFileName(path)!;
            FilePath = path ?? "Unsaved document";
            FolderLabel = path is null ? FilePath : scan?.Report.Source.DisplayPath is { } relative &&
                !Path.IsPathRooted(relative) && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal)
                    ? Path.GetDirectoryName(relative) is { Length: > 0 } folder ? folder : "Workspace root"
                    : Path.GetDirectoryName(path) ?? path;
        }

        internal DocumentTabViewModel? Document { get; }
        internal ParseIssueViewModel Issue { get; }
        internal long Revision { get; }
        internal ScanFile? Scan { get; }
        public string FileName { get; }
        public string FilePath { get; }
        public string FolderLabel { get; }
        public string Location => $"{Issue.Line}:{Issue.Column}";
        public string Message => Issue.Message;
        public string AccessibleLabel => $"{FileName}, {FolderLabel}, line {Issue.Line}, column {Issue.Column}: {Message}";

        internal bool Matches(string term) => FileName.Contains(term, StringComparison.OrdinalIgnoreCase) ||
            FilePath.Contains(term, StringComparison.OrdinalIgnoreCase) ||
            Message.Contains(term, StringComparison.OrdinalIgnoreCase) || Location.Contains(term, StringComparison.Ordinal);
    }
}
