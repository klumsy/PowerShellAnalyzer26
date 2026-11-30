using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed class WorkspaceQuickOpenViewModel : ViewModelBase
{
    private const int MaxMatches = 80;
    private const int MaxFuzzyQueryLength = 160;
    private readonly IWorkspaceFileDiscovery _discovery;
    private readonly Func<bool> _isCurrent;
    private readonly Func<string, CancellationToken, Task<bool>> _open;
    private WorkspaceFileSnapshot? _snapshot;
    private string _query = string.Empty;
    private IReadOnlyList<WorkspaceFileMatch> _matches = [];
    private WorkspaceFileMatch? _selectedFile;
    private string _status = "Scanning workspace files...";
    private bool _isOpening;

    internal WorkspaceQuickOpenViewModel(string root, IWorkspaceFileDiscovery discovery, Func<bool> isCurrent,
        Func<string, CancellationToken, Task<bool>> open)
    {
        Root = root;
        var folderName = Path.GetFileName(Path.TrimEndingDirectorySeparator(root));
        WorkspaceName = string.IsNullOrEmpty(folderName) ? root : folderName;
        _discovery = discovery;
        _isCurrent = isCurrent;
        _open = open;
    }

    public string Root { get; }
    public string WorkspaceName { get; }
    internal bool IsCurrent => _isCurrent();

    public string Query
    {
        get => _query;
        set
        {
            if (SetProperty(ref _query, value ?? string.Empty))
            {
                UpdateMatches();
            }
        }
    }

    public IReadOnlyList<WorkspaceFileMatch> Matches
    {
        get => _matches;
        private set => SetProperty(ref _matches, value);
    }

    public WorkspaceFileMatch? SelectedFile
    {
        get => _selectedFile;
        set
        {
            if (SetProperty(ref _selectedFile, value))
            {
                OnPropertyChanged(nameof(CanOpen));
            }
        }
    }

    public string Status
    {
        get => _status;
        private set => SetProperty(ref _status, value);
    }

    public bool CanOpen => !_isOpening && SelectedFile is not null;

    internal async Task LoadAsync(CancellationToken cancellationToken)
    {
        try
        {
            var snapshot = await _discovery.ScanAsync(Root, cancellationToken);
            if (CanApply(cancellationToken))
            {
                _snapshot = snapshot;
                UpdateMatches();
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            if (CanApply(cancellationToken))
            {
                Status = $"Could not scan the workspace. {error.Message}";
            }
        }
    }

    internal async Task<bool> OpenSelectedAsync(CancellationToken cancellationToken)
    {
        if (!CanApply(cancellationToken) || !CanOpen || SelectedFile is not { } file || !Matches.Contains(file))
        {
            return false;
        }

        _isOpening = true;
        OnPropertyChanged(nameof(CanOpen));
        var submittedQuery = Query;
        var exactPath = Path.IsPathFullyQualified(submittedQuery);
        Status = $"Opening {file.RelativePath}...";
        try
        {
            return await _open(file.FullPath, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return false;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            if (CanApply(cancellationToken))
            {
                if (exactPath && error is IOException && _snapshot is { } snapshot)
                {
                    // The guarded open rejected an indexed path. Do not offer that stale entry again in this dialog.
                    _snapshot = snapshot with { Files = snapshot.Files.Where(candidate => candidate != file).ToArray() };
                    UpdateMatches();
                }
                if (Query == submittedQuery)
                {
                    Status = $"Could not open {file.Name}. {error.Message}";
                }
            }
            return false;
        }
        finally
        {
            _isOpening = false;
            OnPropertyChanged(nameof(CanOpen));
        }
    }

    private bool CanApply(CancellationToken cancellationToken) => !cancellationToken.IsCancellationRequested && IsCurrent;

    private void UpdateMatches()
    {
        if (_snapshot is not { } snapshot)
        {
            return;
        }

        IReadOnlyList<WorkspaceFileMatch> matches;
        string status;
        if (Path.IsPathFullyQualified(Query))
        {
            var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            var exact = snapshot.Files.FirstOrDefault(file => string.Equals(file.FullPath, Query, comparison));
            matches = exact is null ? [] : [exact];
            status = exact is null ? "No indexed workspace file matches that absolute path." : "1 exact path match";
        }
        else if (Query.Length > MaxFuzzyQueryLength)
        {
            matches = [];
            status = $"Search text exceeds {MaxFuzzyQueryLength} characters. Shorten it or paste an absolute workspace path.";
        }
        else
        {
            var query = Query.Trim().Replace('\\', '/');
            var tokens = query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            var ordered = snapshot.Files
                .Where(file => tokens.All(part => file.RelativePath.Contains(part, StringComparison.OrdinalIgnoreCase)))
                .OrderBy(file => Score(file, query))
                .ThenBy(file => file.RelativePath, StringComparer.OrdinalIgnoreCase)
                .ThenBy(file => file.RelativePath, StringComparer.Ordinal).ToArray();
            matches = ordered.Take(MaxMatches).ToArray();
            status = ordered.Length switch
            {
                0 => query.Length == 0 ? "No files found in this workspace." : "No matching files.",
                > MaxMatches => $"Showing {MaxMatches} of {ordered.Length} matches. Type more to narrow the list.",
                1 => "1 match",
                _ => $"{ordered.Length} matches"
            };
        }

        if (snapshot.LimitReached)
        {
            status += " Scan limit reached; some files were not searched.";
        }
        if (snapshot.UnreadableFolders > 0)
        {
            status += $" Skipped {snapshot.UnreadableFolders} unreadable folder(s).";
        }

        Matches = matches;
        SelectedFile = matches.FirstOrDefault();
        Status = status;
    }

    private static int Score(WorkspaceFileMatch file, string query) =>
        file.Name.Equals(query, StringComparison.OrdinalIgnoreCase) ? 0 :
        file.Name.StartsWith(query, StringComparison.OrdinalIgnoreCase) ? 1 :
        file.RelativePath.StartsWith(query, StringComparison.OrdinalIgnoreCase) ? 2 :
        file.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ? 3 :
        file.RelativePath.Contains(query, StringComparison.OrdinalIgnoreCase) ? 4 : 5;
}
