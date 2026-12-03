using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed class WorkspaceTextSearchViewModel : ViewModelBase
{
    private readonly Func<string, bool, IReadOnlyList<WorkspaceTextBuffer>, CancellationToken, WorkspaceSearchPathFilter?, WorkspaceRegexOptions?, Task<WorkspaceTextSearchResults>> _find;
    private readonly Func<bool> _isCurrent;
    private readonly Func<IReadOnlyList<WorkspaceTextBuffer>> _captureOpenBuffers;
    private readonly Func<WorkspaceTextMatch, Func<bool>, CancellationToken, Task<DocumentTabViewModel?>>? _open;
    private readonly Func<WorkspaceTextMatch, Func<bool>, CancellationToken, Task<string?>>? _preview;
    private CancellationTokenSource? _search;
    private CancellationTokenSource? _opening;
    private string _query = string.Empty;
    private string _filePatterns = string.Empty;
    private WorkspaceSearchPathFilter? _fileFilter;
    private string? _fileFilterError;
    private bool _matchCase;
    private bool _useRegex;
    private bool _hasSearched;
    private string _status;
    private WorkspaceTextMatch? _selectedMatch;
    private WorkspaceTextSearchPreview? _previewSnapshot;
    private IReadOnlyList<WorkspaceTextMatch> _matches = [];

    internal WorkspaceTextSearchViewModel(string root, string? folder,
        Func<string, bool, IReadOnlyList<WorkspaceTextBuffer>, CancellationToken, WorkspaceSearchPathFilter?, WorkspaceRegexOptions?, Task<WorkspaceTextSearchResults>> find,
        Func<bool> isCurrent,
        Func<IReadOnlyList<WorkspaceTextBuffer>> captureOpenBuffers,
        Func<WorkspaceTextMatch, Func<bool>, CancellationToken, Task<DocumentTabViewModel?>>? open,
        Func<WorkspaceTextMatch, Func<bool>, CancellationToken, Task<string?>>? preview)
    {
        Root = root;
        Folder = folder;
        ScopePath = folder ?? root;
        var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(root));
        ScopeName = folder is null ? (name.Length == 0 ? root : name) : Path.GetRelativePath(root, folder);
        _status = $"Search PowerShell, XML, JSON, Markdown and text files in this {ScopeKind}.";
        _find = find;
        _isCurrent = isCurrent;
        _captureOpenBuffers = captureOpenBuffers;
        _open = open;
        _preview = preview;
    }

    public string Root { get; }
    private string? Folder { get; }
    private string ScopeKind => Folder is null ? "workspace" : "folder";
    public string Title => Folder is null ? "Find in Files" : "Find in Folder";
    public string Heading => $"Search {ScopeKind} contents";
    public string MatchAction => Folder is null ? "Go to Match" : "Preview Match";
    public string ScopePath { get; }
    public string ScopeName { get; }
    public string Query
    {
        get => _query;
        set
        {
            if (SetProperty(ref _query, value ?? string.Empty)) ResetSearch();
        }
    }
    public bool MatchCase
    {
        get => _matchCase;
        set
        {
            if (SetProperty(ref _matchCase, value)) ResetSearch();
        }
    }
    public bool UseRegex
    {
        get => _useRegex;
        set
        {
            if (!SetProperty(ref _useRegex, value)) return;
            OnPropertyChanged(nameof(QueryPlaceholder));
            ResetSearch();
        }
    }
    public string QueryPlaceholder => UseRegex ? "Find regular expression..." : "Find literal text...";
    public string FilePatterns
    {
        get => _filePatterns;
        set
        {
            if (!SetProperty(ref _filePatterns, value ?? string.Empty)) return;
            WorkspaceSearchPathFilter.TryParse(_filePatterns, out _fileFilter, out _fileFilterError);
            OnPropertyChanged(nameof(HasFilePatterns));
            ResetSearch();
        }
    }
    public bool HasFilePatterns => FilePatterns.Length != 0;
    public WorkspaceTextMatch? SelectedMatch
    {
        get => _selectedMatch;
        set
        {
            if (SetProperty(ref _selectedMatch, value))
            {
                Preview = null;
                RetireOpen();
                OnPropertyChanged(nameof(CanOpen));
            }
        }
    }
    public WorkspaceTextSearchPreview? Preview
    {
        get => _previewSnapshot;
        private set
        {
            if (SetProperty(ref _previewSnapshot, value)) OnPropertyChanged(nameof(HasPreview));
        }
    }
    public bool HasPreview => Preview is not null;
    public IReadOnlyList<WorkspaceTextMatch> Matches
    {
        get => _matches;
        private set => SetProperty(ref _matches, value);
    }
    public string Status
    {
        get => _status;
        private set => SetProperty(ref _status, value);
    }
    public bool CanSearch => _fileFilterError is null && _opening is null && _search is null &&
        Query.Length <= 256 && !string.IsNullOrWhiteSpace(Query) && Query.AsSpan().IndexOfAny('\r', '\n', '\0') < 0;
    public bool CanOfferReplacement => Folder is null;
    public bool CanPrepareReplacement => CanOfferReplacement && CanSearch;
    public bool CanOpen => _opening is null && SelectedMatch is { } match && ContainsExactMatch(match);
    internal bool HasSearched => _hasSearched;
    internal bool IsCurrent => _isCurrent();
    internal bool ContainsExactMatch(WorkspaceTextMatch match) => Matches.Any(candidate => ReferenceEquals(candidate, match));
    internal WorkspaceReplaceSeed? PrepareReplacement() => CanPrepareReplacement && IsCurrent
        ? new(Query, MatchCase, FilePatterns, UseRegex) : null;

    internal async Task SearchAsync(CancellationToken lifetime)
    {
        if (!CanSearch || lifetime.IsCancellationRequested || !IsCurrent) return;

        using var request = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
        _search = request;
        _hasSearched = false;
        SelectedMatch = null;
        Matches = [];
        Status = $"Searching {ScopeKind} files...";
        NotifySearchActions();
        try
        {
            var result = await _find(Query, MatchCase, _captureOpenBuffers(), request.Token, _fileFilter,
                UseRegex ? new WorkspaceRegexOptions() : null);
            if (Ready())
            {
                if (result.Error is { } error)
                {
                    Status = error;
                    return;
                }
                Matches = result.Matches;
                SelectedMatch = Matches.FirstOrDefault();
                _hasSearched = true;
                Status = result.ResultLimitReached ? $"Showing the first {Matches.Count} matches. Narrow the search for more precise results." : Matches.Count switch
                {
                    0 => "No matches found.",
                    1 => "1 match",
                    _ => $"{Matches.Count} matches"
                };
                if (result.ScanLimitReached) Status += " Search limit reached; some text was not scanned.";
                if (result.SkippedItems > 0) Status += $" Skipped {result.SkippedItems} unreadable, binary, or oversized item(s).";
            }
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested)
        {
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            if (Ready()) Status = $"Could not search the {ScopeKind}. {error.Message}";
        }
        finally
        {
            if (ReferenceEquals(_search, request))
            {
                _search = null;
                NotifySearchActions();
            }
        }

        bool Ready() => ReferenceEquals(_search, request) && !request.IsCancellationRequested && IsCurrent;
    }

    internal async Task<WorkspaceTextSearchAction?> OpenSelectedAsync(CancellationToken lifetime)
    {
        if (!IsCurrent || lifetime.IsCancellationRequested || !CanOpen || SelectedMatch is not { } match)
        {
            return null;
        }

        var resultSet = Matches;
        using var request = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
        _opening = request;
        Preview = null;
        OnPropertyChanged(nameof(CanOpen));
        NotifySearchActions();
        try
        {
            if (Folder is not null)
            {
                var text = await _preview!(match, RequestIsCurrent, request.Token);
                if (RequestIsCurrent() && text is not null && match.LocateIn(text) is { } offset)
                {
                    var preview = WorkspaceTextSearchPreview.Create(match, text, offset);
                    Preview = preview;
                    Status = "Read-only snapshot. No file was opened.";
                    return new(null, preview);
                }
            }
            else if (await _open!(match, RequestIsCurrent, request.Token) is { } document && RequestIsCurrent())
            {
                return new(new(match, document, document.SourcePath), null);
            }
            if (RequestIsCurrent()) Status = "That line changed or is unavailable. Search again to update the results.";
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested)
        {
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            if (RequestIsCurrent()) Status = $"Could not {(Folder is null ? "open" : "preview")} the match. {error.Message}";
        }
        finally
        {
            if (ReferenceEquals(_opening, request))
            {
                _opening = null;
                OnPropertyChanged(nameof(CanOpen));
                NotifySearchActions();
            }
        }
        return null;

        bool RequestIsCurrent() => ReferenceEquals(_opening, request) && !request.IsCancellationRequested && IsCurrent && ReferenceEquals(resultSet, Matches) &&
            ReferenceEquals(match, SelectedMatch);
    }

    private void ResetSearch()
    {
        var old = _search;
        _search = null;
        old?.Cancel();
        RetireOpen();
        Preview = null;
        _hasSearched = false;
        SelectedMatch = null;
        Matches = [];
        Status = _fileFilterError ?? $"Press Enter or Search to scan the {ScopeKind}.";
        NotifySearchActions();
    }

    private void RetireOpen()
    {
        if (_opening is not { } old) return;
        _opening = null;
        old.Cancel();
        NotifySearchActions();
    }

    private void NotifySearchActions()
    {
        OnPropertyChanged(nameof(CanSearch));
        OnPropertyChanged(nameof(CanPrepareReplacement));
    }
}

internal abstract record WorkspaceTextSearchExit;
internal sealed record WorkspaceTextSearchActivation(WorkspaceTextMatch Match, DocumentTabViewModel Document, string? SourcePath) : WorkspaceTextSearchExit;
internal sealed record WorkspaceReplaceSeed(string Query, bool MatchCase, string FilePatterns, bool UseRegex) : WorkspaceTextSearchExit;
internal sealed record WorkspaceTextSearchAction(WorkspaceTextSearchActivation? Activation, WorkspaceTextSearchPreview? Preview);

public sealed record WorkspaceTextSearchPreview(string Location, string Text, int MatchStart, int MatchLength)
{
    internal static WorkspaceTextSearchPreview Create(WorkspaceTextMatch match, string text, int offset)
    {
        const int context = 600;
        var start = Math.Max(0, offset - context);
        var end = Math.Min(text.Length, offset + match.MatchedText.Length + context);
        if (start > 0 && char.IsLowSurrogate(text[start])) start--;
        if (end < text.Length && char.IsLowSurrogate(text[end])) end++;
        return new(match.Location, text[start..end], offset - start, match.MatchedText.Length);
    }
}
