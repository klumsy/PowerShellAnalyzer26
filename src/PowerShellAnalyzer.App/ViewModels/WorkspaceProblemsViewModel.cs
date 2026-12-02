using System.Collections.Specialized;
using System.ComponentModel;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed class WorkspaceProblemsViewModel : ViewModelBase, IDisposable
{
    private readonly MainWindowViewModel _owner;
    private readonly WorkspaceDiagnosticTarget? _target;
    private readonly Func<bool>? _targetIsCurrent;
    private readonly HashSet<DocumentTabViewModel> _documents = [];
    private readonly CancellationTokenSource _lifetime = new();
    private CancellationTokenSource? _pendingScan;
    private MainWindowViewModel.WorkspaceProblemScope? _scope;
    private IReadOnlyList<ScanFile> _scannedFiles = [];
    private MainWindowViewModel.WorkspaceProblemScope? _analysisScope;
    private IReadOnlyList<ScanFile> _analysisFiles = [];
    private bool _pendingAnalysis;
    private string _scanStatus = string.Empty;
    private bool _navigating;
    private bool _disposed;
    private string _query = string.Empty;
    private WorkspaceProblem? _selected;
    private IReadOnlyList<WorkspaceProblem> _problems = [];
    private IReadOnlyList<WorkspaceProblem> _visible = [];
    private bool _projecting;

    internal WorkspaceProblemsViewModel(MainWindowViewModel owner, WorkspaceDiagnosticTarget? target = null,
        Func<bool>? targetIsCurrent = null)
    {
        _owner = owner;
        _target = target;
        _targetIsCurrent = targetIsCurrent;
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
    public string ScopeLabel => _target?.RelativePath ?? "PowerShell diagnostics";
    public bool IsWorkspaceScope => _target is null;
    public bool HasNoVisibleProblems => _visible.Count == 0;
    public string EmptyMessage => _pendingScan is not null ? "Checking PowerShell sources..." : _problems.Count != 0
        ? "No issues match this filter."
        : _scope is not null || _analysisScope is not null ? "No current issues in the sources checked."
        : "No current tab issues. Use F8 to parse the active tab.";
    public string CountLabel => _visible.Count == _problems.Count
        ? $"{_problems.Count} {(_problems.Count == 1 ? "issue" : "issues")}"
        : $"{_visible.Count} of {_problems.Count} issues";

    public WorkspaceProblem? Selected
    {
        get => _selected;
        set
        {
            if (!_projecting && (value is null || _visible.Contains(value)) && SetProperty(ref _selected, value))
            {
                OnPropertyChanged(nameof(CanGoTo));
                OnPropertyChanged(nameof(CanReviewCorrection));
            }
        }
    }

    public bool CanGoTo => !_navigating && _selected is { } problem && Owns(problem);
    public bool CanReviewCorrection => CanGoTo && _selected?.Issue.Correction is not null;

    public bool CanScanFolder => !_disposed && !_navigating && !_pendingAnalysis && _owner.CanOpenWorkspaceQuickOpen && ScopeIsCurrent();
    public bool CanAnalyze => IsWorkspaceScope && !_disposed && !_navigating && _pendingScan is null;
    public bool CanAnalyzeFolder => CanAnalyze && _owner.CanOpenWorkspaceQuickOpen;
    public bool CanCancelAnalysis => _pendingAnalysis && _pendingScan is not null;
    public string ScanButtonLabel => _pendingScan is null || _pendingAnalysis
        ? _target is { IsFolder: false } ? "Check File" : "Scan Folder" : "Cancel Scan";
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

    internal bool Owns(WorkspaceProblem problem) => !_disposed && ScopeIsCurrent() && _visible.Contains(problem) && IsCurrent(problem);

    internal Task ScanOrCancelAsync() => CheckSourcesAsync(analyze: false, folder: true);

    internal Task AnalyzeOrCancelAsync(bool folder) => CheckSourcesAsync(analyze: true, folder);

    private async Task CheckSourcesAsync(bool analyze, bool folder)
    {
        if (_pendingScan is { } running)
        {
            if (analyze != _pendingAnalysis) return;
            _pendingScan = null;
            _pendingAnalysis = false;
            running.Cancel();
            ScanStatus = analyze ? "Rule analysis canceled." : "Folder scan canceled.";
            OnScanStateChanged();
            return;
        }
        if ((analyze ? !CanAnalyze : !CanScanFolder) ||
            _owner.CaptureWorkspaceProblemScope(folder, _target, _targetIsCurrent) is not { } scope)
            return;

        using var request = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _pendingScan = request;
        _pendingAnalysis = analyze;
        if (analyze)
        {
            _analysisScope = null;
            _analysisFiles = [];
        }
        else
        {
            _scope = null;
            _scannedFiles = [];
        }
        var drafts = new Dictionary<WorkspaceSymbolBuffer, DraftStamp>(ReferenceEqualityComparer.Instance);
        foreach (var document in _owner.Documents)
        {
            var buffer = new WorkspaceSymbolBuffer(document.Title, document.SourcePath, document.Text,
                ReferenceEquals(document, _owner.SelectedDocument));
            drafts.Add(buffer, new(document, document.TextRevision, document.SourcePathRevision));
        }
        ScanStatus = analyze ? "Running built-in ScriptAnalyzer rules without running scripts..." :
            _target is { IsFolder: false } ? "Checking file without running it..." : "Scanning folder without running scripts...";
        OnScanStateChanged();
        Refresh();

        try
        {
            var buffers = drafts.Keys.ToArray();
            var result = analyze ? await _owner.AnalyzeWorkspaceProblemsAsync(scope, buffers, request.Token) :
                await _owner.ScanWorkspaceProblemsAsync(scope, buffers, request.Token);
            if (_disposed || !ReferenceEquals(_pendingScan, request) || !scope.IsCurrent())
                return;

            var files = result.Reports.Select(report => new ScanFile(report,
                report.Source.Buffer is { } buffer ? drafts[buffer] : null, analyze)).ToArray();
            if (analyze)
            {
                _analysisScope = result.AnalyzerStatus is null ? scope : null;
                _analysisFiles = files;
            }
            else
            {
                _scope = scope;
                _scannedFiles = files;
            }
            var refreshed = files.Count(file => file.Draft is { } draft && !draft.IsCurrent(_owner));
            var detail = analyze ? $"Analyzed {result.ParsedSources} sources with built-in ScriptAnalyzer rules." :
                $"Checked {result.ParsedSources} sources.";
            ScanStatus = result.AnalyzerStatus ?? (detail +
                (result.SyntaxOnlySources == 0 ? "" : analyze
                    ? $" {result.SyntaxOnlySources} analyzed without dependency declarations."
                    : $" {result.SyntaxOnlySources} syntax-only (dependencies not resolved).") +
                (result.SkippedByParser == 0 ? "" : $" {result.SkippedByParser} skipped (parser context required).") +
                (result.UnreadableSources == 0 ? "" : $" {result.UnreadableSources} unreadable.") +
                (result.LimitReached ? " Scan limit reached." : "") +
                (refreshed == 0 ? "" : " Some drafts changed. Check again for their latest issues."));
            Refresh();
            Selected ??= VisibleProblems.FirstOrDefault();
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested)
        {
        }
        catch (Exception error)
        {
            if (!_disposed && ReferenceEquals(_pendingScan, request) && scope.IsCurrent())
                ScanStatus = $"Could not {(analyze ? "analyze sources" : "scan folder")}: {error.Message}";
        }
        finally
        {
            if (ReferenceEquals(_pendingScan, request))
            {
                _pendingScan = null;
                _pendingAnalysis = false;
                if (!scope.IsCurrent() && !_disposed)
                    ScanStatus = "The folder changed. Scan again.";
                OnScanStateChanged();
            }
        }
    }

    internal async Task<ProblemNavigation?> NavigateAsync(WorkspaceProblem problem, ScriptRuleCorrection? correction = null)
    {
        if (_navigating || !Owns(problem) || correction is not null && !ReferenceEquals(correction, problem.Issue.Correction))
            return null;
        Selected = problem;
        var origin = _owner.CaptureSourceNavigationPoint();
        if (problem.Scan is not { } scan)
            return new(problem.Document!, problem.Issue, origin);

        if (scan.Draft is { } draft)
        {
            draft.Document.KeepOpen();
            return Navigation(draft.Document);
        }
        if ((scan.IsAnalysis ? _analysisScope : _scope) is not { } scope)
            return null;

        _navigating = true;
        OnScanStateChanged();
        ProblemNavigation? navigation = null;
        try
        {
            var opened = await _owner.OpenVerifiedProblemSourceAsync(scope, scan.Report.Source,
                () => Owns(problem) && ReferenceEquals(Selected, problem), document =>
                {
                    navigation = Navigation(document);
                }, _lifetime.Token);
            if (!opened && !_disposed && ReferenceEquals(Selected, problem))
            {
                ScanStatus = "The source changed or is unavailable. Scan again before navigating.";
                if (scan.IsAnalysis) _analysisFiles = _analysisFiles.Where(file => !ReferenceEquals(file, scan)).ToArray();
                else _scannedFiles = _scannedFiles.Where(file => !ReferenceEquals(file, scan)).ToArray();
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

        ProblemNavigation Navigation(DocumentTabViewModel document)
        {
            if (!scan.IsAnalysis)
                _owner.ApplyWorkspaceProblemFeedback(document, scan.Report.Parse, scan.Issues);
            return new(document, problem.Issue, origin, scan.IsAnalysis ? scan.Report.Source.Text : null,
                scan.IsAnalysis ? _analysisScope?.IsCurrent : null, correction);
        }
    }

    private void OnScanStateChanged()
    {
        OnPropertyChanged(nameof(CanScanFolder));
        OnPropertyChanged(nameof(CanAnalyze));
        OnPropertyChanged(nameof(CanAnalyzeFolder));
        OnPropertyChanged(nameof(CanCancelAnalysis));
        OnPropertyChanged(nameof(ScanButtonLabel));
        OnPropertyChanged(nameof(CanGoTo));
        OnPropertyChanged(nameof(CanReviewCorrection));
        OnPropertyChanged(nameof(EmptyMessage));
    }

    private void OnOwnerChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(MainWindowViewModel.WorkspaceFolderPath) &&
            !(e.PropertyName == nameof(MainWindowViewModel.IsFileExplorerVisible) && !ScopeIsCurrent()))
            return;

        var pending = _pendingScan;
        _pendingScan = null;
        _pendingAnalysis = false;
        pending?.Cancel();
        _scope = null;
        _scannedFiles = [];
        _analysisScope = null;
        _analysisFiles = [];
        ScanStatus = _target is null ? "The folder changed. Scan again." : "The Explorer scope changed. Close and reopen to check it.";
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
        return (scan.IsAnalysis ? _analysisScope : _scope)?.IsCurrent() == true && IsVisibleScanFile(scan);
    }

    private bool IsVisibleScanFile(ScanFile file) => file.Draft is { } draft
        ? draft.IsCurrent(_owner) && (file.IsAnalysis || !(draft.Document.ParseIssues.Count > 0 &&
            draft.Document.ParseFeedbackRevision == draft.TextRevision))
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
        var current = ScopeIsCurrent();
        var live = _owner.Documents.Where(doc => current && _target?.Contains(doc.SourcePath) != false &&
                doc.ParseFeedbackRevision == doc.TextRevision)
            .SelectMany(doc => doc.ParseIssues.Select(issue => new WorkspaceProblem(doc, issue, doc.TextRevision)));
        if (_scope?.IsCurrent() == true)
            live = live.Concat(_scannedFiles.Where(IsVisibleScanFile).SelectMany(file => file.Problems));
        if (_analysisScope?.IsCurrent() == true)
            live = live.Concat(_analysisFiles.Where(IsVisibleScanFile).SelectMany(file => file.Problems));
        _problems = live.ToArray();
        Filter();
    }

    private bool ScopeIsCurrent() => _targetIsCurrent?.Invoke() != false;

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
            OnPropertyChanged(nameof(CanReviewCorrection));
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
        internal ScanFile(WorkspaceDiagnosticReport report, DraftStamp? draft, bool isAnalysis)
        {
            Report = report;
            Draft = draft;
            IsAnalysis = isAnalysis;
            Issues = report.Parse.Issues.Select(issue => new ParseIssueViewModel(issue)).ToArray();
            Problems = Issues.Select(issue => new WorkspaceProblem(draft?.Document, issue, draft?.TextRevision ?? 0, this)).ToArray();
        }

        internal WorkspaceDiagnosticReport Report { get; }
        internal DraftStamp? Draft { get; }
        internal bool IsAnalysis { get; }
        internal ParseIssueViewModel[] Issues { get; }
        internal WorkspaceProblem[] Problems { get; }
    }

    internal sealed class ProblemNavigation(DocumentTabViewModel document, ParseIssueViewModel issue,
        MainWindowViewModel.SourceNavigationPoint? origin, string? analyzedText = null, Func<bool>? scopeCurrent = null,
        ScriptRuleCorrection? correction = null)
    {
        internal DocumentTabViewModel Document { get; } = document;
        internal ParseIssueViewModel Issue { get; } = issue;
        internal MainWindowViewModel.SourceNavigationPoint? Origin { get; } = origin;
        internal ScriptRuleCorrection? Correction { get; } = correction;
        private long TextRevision { get; } = document.TextRevision;
        private long PathRevision { get; } = document.SourcePathRevision;

        internal bool IsCurrent(MainWindowViewModel owner) => owner.Documents.Contains(Document) &&
            TextRevision == Document.TextRevision && PathRevision == Document.SourcePathRevision &&
            (analyzedText is not null ? scopeCurrent?.Invoke() == true && string.Equals(Document.Text, analyzedText, StringComparison.Ordinal) :
                Document.ParseFeedbackRevision == TextRevision && Document.ParseIssues.Contains(Issue));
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
        public bool IsRule => Issue.RuleId is not null;
        public bool IsWarning => Issue.RuleSeverity is "Warning" or "Information";
        public string Kind => Issue.RuleId is { } rule ? $"{Issue.RuleSeverity}  /  {rule}" : "Parse error";
        public string AccessibleLabel => $"{FileName}, {FolderLabel}, line {Issue.Line}, column {Issue.Column}, {Kind}: {Message}";

        internal bool Matches(string term) => FileName.Contains(term, StringComparison.OrdinalIgnoreCase) ||
            FilePath.Contains(term, StringComparison.OrdinalIgnoreCase) ||
            Message.Contains(term, StringComparison.OrdinalIgnoreCase) || Location.Contains(term, StringComparison.Ordinal) ||
            Kind.Contains(term, StringComparison.OrdinalIgnoreCase);
    }
}
