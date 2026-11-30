using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed class WorkspaceQuickOpenViewModel : ViewModelBase
{
    private const int MaxMatches = 80;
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
                Status = $"Could not open {file.Name}. {error.Message}";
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

        var query = Query.Trim().Replace('\\', '/');
        var tokens = query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var ordered = snapshot.Files
            .Where(file => tokens.All(part => file.RelativePath.Contains(part, StringComparison.OrdinalIgnoreCase)))
            .OrderBy(file => Score(file, query))
            .ThenBy(file => file.RelativePath, StringComparer.OrdinalIgnoreCase)
            .ThenBy(file => file.RelativePath, StringComparer.Ordinal).ToArray();
        Matches = ordered.Take(MaxMatches).ToArray();
        SelectedFile = Matches.FirstOrDefault();

        Status = ordered.Length switch
        {
            0 => query.Length == 0 ? "No files found in this workspace." : "No matching files.",
            > MaxMatches => $"Showing {MaxMatches} of {ordered.Length} matches. Type more to narrow the list.",
            1 => "1 match",
            _ => $"{ordered.Length} matches"
        };
        if (snapshot.LimitReached)
        {
            Status += " Scan limit reached; some files were not searched.";
        }
        if (snapshot.UnreadableFolders > 0)
        {
            Status += $" Skipped {snapshot.UnreadableFolders} unreadable folder(s).";
        }
    }

    private static int Score(WorkspaceFileMatch file, string query) =>
        file.Name.Equals(query, StringComparison.OrdinalIgnoreCase) ? 0 :
        file.Name.StartsWith(query, StringComparison.OrdinalIgnoreCase) ? 1 :
        file.RelativePath.StartsWith(query, StringComparison.OrdinalIgnoreCase) ? 2 :
        file.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ? 3 :
        file.RelativePath.Contains(query, StringComparison.OrdinalIgnoreCase) ? 4 : 5;
}
