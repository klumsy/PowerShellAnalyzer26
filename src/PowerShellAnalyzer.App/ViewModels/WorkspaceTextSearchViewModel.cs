using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed class WorkspaceTextSearchViewModel : ViewModelBase
{
    private readonly IWorkspaceTextSearch _textSearch;
    private readonly Func<bool> _isCurrent;
    private readonly Func<IReadOnlyList<WorkspaceTextBuffer>> _captureOpenBuffers;
    private readonly Func<WorkspaceTextMatch, Func<bool>, CancellationToken, Task<bool>> _open;
    private CancellationTokenSource? _search;
    private string _query = string.Empty;
    private bool _matchCase;
    private bool _isOpening;
    private bool _hasSearched;
    private string _status = "Search PowerShell, XML, JSON, Markdown and text files in this workspace.";
    private WorkspaceTextMatch? _selectedMatch;
    private IReadOnlyList<WorkspaceTextMatch> _matches = [];

    internal WorkspaceTextSearchViewModel(string root, IWorkspaceTextSearch textSearch, Func<bool> isCurrent,
        Func<IReadOnlyList<WorkspaceTextBuffer>> captureOpenBuffers, Func<WorkspaceTextMatch, Func<bool>, CancellationToken, Task<bool>> open)
    {
        Root = root;
        var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(root));
        WorkspaceName = name.Length == 0 ? root : name;
        _textSearch = textSearch;
        _isCurrent = isCurrent;
        _captureOpenBuffers = captureOpenBuffers;
        _open = open;
    }

    public string Root { get; }
    public string WorkspaceName { get; }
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
    public WorkspaceTextMatch? SelectedMatch
    {
        get => _selectedMatch;
        set
        {
            if (SetProperty(ref _selectedMatch, value)) OnPropertyChanged(nameof(CanOpen));
        }
    }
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
    public bool CanSearch => !_isOpening && _search is null && Query.Length <= 256 && !string.IsNullOrWhiteSpace(Query);
    public bool CanOpen => !_isOpening && SelectedMatch is not null;
    internal bool HasSearched => _hasSearched;
    internal bool IsCurrent => _isCurrent();

    internal async Task SearchAsync(CancellationToken lifetime)
    {
        if (!CanSearch || lifetime.IsCancellationRequested || !IsCurrent) return;

        using var request = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
        _search = request;
        _hasSearched = false;
        SelectedMatch = null;
        Matches = [];
        Status = "Searching workspace files...";
        OnPropertyChanged(nameof(CanSearch));
        try
        {
            var result = await _textSearch.FindAsync(Root, Query, MatchCase, _captureOpenBuffers(), request.Token);
            if (Ready())
            {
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
            if (Ready()) Status = $"Could not search the workspace. {error.Message}";
        }
        finally
        {
            if (ReferenceEquals(_search, request))
            {
                _search = null;
                OnPropertyChanged(nameof(CanSearch));
            }
        }

        bool Ready() => ReferenceEquals(_search, request) && !request.IsCancellationRequested && IsCurrent;
    }

    internal async Task<WorkspaceTextMatch?> OpenSelectedAsync(CancellationToken lifetime)
    {
        if (!IsCurrent || lifetime.IsCancellationRequested || !CanOpen || SelectedMatch is not { } match || !Matches.Contains(match))
        {
            return null;
        }

        var resultSet = Matches;
        _isOpening = true;
        OnPropertyChanged(nameof(CanOpen));
        OnPropertyChanged(nameof(CanSearch));
        try
        {
            if (await _open(match, RequestIsCurrent, lifetime) && RequestIsCurrent()) return match;
            if (RequestIsCurrent()) Status = "That line changed or is unavailable. Search again to update the results.";
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested)
        {
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            if (RequestIsCurrent()) Status = $"Could not open the match. {error.Message}";
        }
        finally
        {
            _isOpening = false;
            OnPropertyChanged(nameof(CanOpen));
            OnPropertyChanged(nameof(CanSearch));
        }
        return null;

        bool RequestIsCurrent() => !lifetime.IsCancellationRequested && IsCurrent && ReferenceEquals(resultSet, Matches) &&
            ReferenceEquals(match, SelectedMatch);
    }

    private void ResetSearch()
    {
        var old = _search;
        _search = null;
        old?.Cancel();
        _hasSearched = false;
        SelectedMatch = null;
        Matches = [];
        Status = "Press Enter or Search to scan the workspace.";
        OnPropertyChanged(nameof(CanSearch));
    }
}
