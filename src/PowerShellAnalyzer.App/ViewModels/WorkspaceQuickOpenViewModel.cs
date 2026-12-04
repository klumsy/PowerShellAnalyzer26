using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

internal enum WorkspaceQuickOpenAction { Open, Preview, Reveal }

public sealed partial class WorkspaceQuickOpenViewModel : ViewModelBase
{
    private const int MaxMatches = 80;
    private const int MaxFuzzyQueryLength = 160;
    private readonly IWorkspaceFileDiscovery _discovery;
    private readonly Func<bool> _isCurrent;
    private readonly Func<WorkspaceQuickOpenAction, string, QuickOpenCoordinate?, QuickOpenSymbolTarget?, Func<bool>, CancellationToken,
        Task<(bool Applied, WorkspaceSymbolNavigation? Navigation)>> _apply;
    private WorkspaceFileSnapshot? _snapshot;
    private string _query = string.Empty;
    private IReadOnlyList<WorkspaceFileMatch> _matches = [];
    private WorkspaceFileMatch? _selectedFile;
    private string _status = "Scanning workspace files...";
    private bool _isOpening;
    private bool _isAbsoluteQuery;
    private QuickOpenCoordinate? _coordinate;
    private long _selectionRevision;

    internal WorkspaceQuickOpenViewModel(string root, IWorkspaceFileDiscovery discovery, Func<bool> isCurrent,
        Func<WorkspaceQuickOpenAction, string, QuickOpenCoordinate?, QuickOpenSymbolTarget?, Func<bool>, CancellationToken,
            Task<(bool Applied, WorkspaceSymbolNavigation? Navigation)>> apply,
        Func<string, Func<bool>, CancellationToken, Task<QuickOpenSymbolSource?>> readSymbols)
    {
        Root = root;
        var folderName = Path.GetFileName(Path.TrimEndingDirectorySeparator(root));
        WorkspaceName = string.IsNullOrEmpty(folderName) ? root : folderName;
        _discovery = discovery;
        _isCurrent = isCurrent;
        _apply = apply;
        _readSymbols = readSymbols;
    }

    public string Root { get; }
    public string WorkspaceName { get; }
    internal bool IsCurrent => _isCurrent();
    internal WorkspaceQuickOpenAction? CompletedAction { get; private set; }
    internal string? CompletedPath { get; private set; }
    internal WorkspaceSymbolNavigation? CompletedNavigation { get; private set; }

    public string Query
    {
        get => _query;
        set
        {
            if (SetProperty(ref _query, value ?? string.Empty))
            {
                _selectionRevision++;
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
                _selectionRevision++;
                if (IsPickingSymbol) SetSymbolSource(null);
                OnPropertyChanged(nameof(CanReveal));
                OnPropertyChanged(nameof(CanOpen));
            }
        }
    }

    public string Status
    {
        get => _status;
        private set => SetProperty(ref _status, value);
    }

    public bool CanReveal => !_isOpening && SelectedFile is not null;
    public bool CanOpen => CanReveal && (!IsPickingSymbol || SelectedSymbol is not null);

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

    internal async Task<bool> ApplySelectedAsync(WorkspaceQuickOpenAction action, CancellationToken cancellationToken)
    {
        if (!CanApply(cancellationToken) || !(action == WorkspaceQuickOpenAction.Reveal ? CanReveal : CanOpen) ||
            SelectedFile is not { } file || !Matches.Any(row => ReferenceEquals(row, file)))
        {
            return false;
        }

        _isOpening = true;
        OnPropertyChanged(nameof(CanReveal));
        OnPropertyChanged(nameof(CanOpen));
        var submittedQuery = Query;
        var revision = _selectionRevision;
        var exactPath = _isAbsoluteQuery;
        var coordinate = action == WorkspaceQuickOpenAction.Reveal ? null : _coordinate;
        var (verb, progress) = action switch
        {
            WorkspaceQuickOpenAction.Preview => ("preview", "Previewing"),
            WorkspaceQuickOpenAction.Reveal => ("reveal", "Revealing"),
            _ => ("open", "Opening")
        };
        Status = $"{progress} {file.RelativePath}...";
        try
        {
            QuickOpenSymbolTarget? symbol = null;
            if (action != WorkspaceQuickOpenAction.Reveal && _symbolQuery is { } symbolQuery)
            {
                if (_symbolSource is null)
                {
                    Status = $"Reading symbols in {file.RelativePath}...";
                    var loaded = await _readSymbols(file.FullPath, StillRequested, cancellationToken);
                    if (!StillRequested()) return false;
                    if (loaded is null)
                    {
                        Status = $"Could not read current source for {file.Name}.";
                        return false;
                    }
                    SetSymbolSource(loaded);
                    if (symbolQuery.Length == 0 || SymbolMatches.Count != 1) return false;
                    revision = _selectionRevision;
                }

                if (_symbolSource is not { } source || SelectedSymbol is not { } declaration ||
                    !SymbolMatches.Any(candidate => ReferenceEquals(candidate, declaration))) return false;
                if (!source.IsCurrent())
                {
                    RetireSymbols();
                    return false;
                }
                symbol = new(source, declaration);
            }

            var (applied, navigation) = await _apply(action, file.FullPath, coordinate, symbol, StillRequested, cancellationToken);
            if (applied)
            {
                CompletedAction = action;
                CompletedPath = file.FullPath;
                CompletedNavigation = navigation;
                return true;
            }
            if (StillRequested())
            {
                if (symbol is not null) RetireSymbols();
                else Status = $"Could not {verb} {file.Name}. The request is no longer current.";
            }
            return false;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return false;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            if (StillRequested())
            {
                if (exactPath && _symbolQuery is null && error is IOException && _snapshot is { } snapshot)
                {
                    // The guarded open rejected an indexed path. Do not offer that stale entry again in this dialog.
                    _snapshot = snapshot with { Files = snapshot.Files.Where(candidate => candidate != file).ToArray() };
                    UpdateMatches();
                }
                if (Query == submittedQuery)
                {
                    Status = $"Could not {verb} {file.Name}. {error.Message}";
                }
            }
            return false;
        }
        finally
        {
            _isOpening = false;
            OnPropertyChanged(nameof(CanReveal));
            OnPropertyChanged(nameof(CanOpen));
        }

        bool StillRequested() => CanApply(cancellationToken) && revision == _selectionRevision && ReferenceEquals(SelectedFile, file);

        void RetireSymbols()
        {
            SetSymbolSource(null);
            Status = $"Source changed for {file.Name}. Find the symbol again.";
        }
    }

    private bool CanApply(CancellationToken cancellationToken) => !cancellationToken.IsCancellationRequested && IsCurrent;

    private void UpdateMatches()
    {
        if (_snapshot is not { } snapshot)
        {
            return;
        }

        var previousSymbolFile = _symbolFileQuery;
        var fileQuery = Query;
        _symbolFileQuery = _symbolQuery = null;
        var coordinate = QuickOpenCoordinate.Split(Query, out var coordinateQuery);
        var separator = Query.LastIndexOf('@');
        var literalMatch = coordinate is not null || separator > 0 ? FindExact(Query) : null;
        WorkspaceFileMatch[]? literalNames = null;
        if (literalMatch is null && coordinate is null && separator > 0 && Query.AsSpan(0, separator).Trim().Length > 0)
        {
            var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            literalNames = snapshot.Files.Where(file => string.Equals(file.Name, Query, comparison)).Take(MaxMatches).ToArray();
            if (literalNames.Length == 0)
            {
                _symbolFileQuery = fileQuery = Query[..separator].Trim();
                _symbolQuery = Query[(separator + 1)..].Trim();
            }
        }
        if (_symbolSource is not null && _symbolQuery is { Length: <= MaxFuzzyQueryLength } && _symbolFileQuery == previousSymbolFile)
        {
            UpdateSymbolMatches();
            return;
        }
        SetSymbolSource(null);
        // A complete indexed filename takes precedence over a numeric colon suffix or a symbol query.
        _coordinate = literalMatch is null ? coordinate : null;
        if (_coordinate is not null) fileQuery = coordinateQuery;

        _isAbsoluteQuery = Path.IsPathFullyQualified(fileQuery);
        IReadOnlyList<WorkspaceFileMatch> matches;
        string status;
        if (literalMatch is not null)
        {
            matches = [literalMatch];
            status = "1 exact path match";
        }
        else if (literalNames is { Length: > 0 })
        {
            matches = literalNames;
            status = matches.Count == 1 ? "1 exact filename match" : $"{matches.Count} exact filename matches";
        }
        else if (_symbolQuery is { Length: > MaxFuzzyQueryLength })
        {
            matches = [];
            status = $"Symbol search text exceeds {MaxFuzzyQueryLength} characters.";
        }
        else if (_coordinate is { IsValid: false })
        {
            matches = [];
            status = "Line and column must be positive whole numbers.";
        }
        else if (_isAbsoluteQuery)
        {
            var exact = FindExact(fileQuery);
            matches = exact is null ? [] : [exact];
            status = exact is null ? "No indexed workspace file matches that absolute path." : "1 exact path match";
        }
        else if (fileQuery.Length > MaxFuzzyQueryLength)
        {
            matches = [];
            status = $"Search text exceeds {MaxFuzzyQueryLength} characters. Shorten it or paste an absolute workspace path.";
        }
        else
        {
            var query = fileQuery.Trim().Replace('\\', '/');
            var tokens = query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            var ordered = snapshot.Files.Select(file => (File: file, Rank: Score(file, query, tokens)))
                .Where(match => match.Rank is not null)
                .OrderBy(match => match.Rank)
                .ThenBy(match => match.File.RelativePath, StringComparer.OrdinalIgnoreCase)
                .ThenBy(match => match.File.RelativePath, StringComparer.Ordinal).Select(match => match.File).ToArray();
            matches = ordered.Take(MaxMatches).ToArray();
            status = ordered.Length switch
            {
                0 => query.Length == 0 ? "No files found in this workspace." : "No matching files.",
                > MaxMatches => $"Showing {MaxMatches} of {ordered.Length} matches. Type more to narrow the list.",
                1 => "1 match",
                _ => $"{ordered.Length} matches"
            };
        }

        if (matches.Count > 0 && _coordinate is { } destination)
        {
            status = $"Line {destination.Line}, column {destination.Column} on Open or Preview. {status}";
        }
        else if (matches.Count > 0 && _symbolQuery is not null)
        {
            status = $"Enter finds symbols in the selected file. {status}";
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

        WorkspaceFileMatch? FindExact(string path)
        {
            var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            if (Path.IsPathFullyQualified(path))
                return snapshot.Files.FirstOrDefault(file => string.Equals(file.FullPath, path, comparison));

            var relative = OperatingSystem.IsWindows() ? path.Replace('\\', '/') : path;
            return snapshot.Files.FirstOrDefault(file => string.Equals(file.RelativePath, relative, comparison));
        }
    }

    private static (int Tier, int Distance)? Score(WorkspaceFileMatch file, string query, string[] tokens)
    {
        if (tokens.All(part => file.RelativePath.Contains(part, StringComparison.OrdinalIgnoreCase)))
        {
            if (file.RelativePath.Equals(query, StringComparison.OrdinalIgnoreCase) || file.Name.Equals(query, StringComparison.OrdinalIgnoreCase)) return (0, 0);
            if (file.Name.StartsWith(query, StringComparison.OrdinalIgnoreCase)) return (1, 0);
            if (file.RelativePath.StartsWith(query, StringComparison.OrdinalIgnoreCase)) return (2, 0);
            if (file.Name.Contains(query, StringComparison.OrdinalIgnoreCase)) return (3, 0);
            return (4, 0);
        }

        var distance = 0;
        foreach (var token in tokens)
        {
            if (file.RelativePath.Contains(token, StringComparison.OrdinalIgnoreCase)) continue;
            if (SubsequenceDistance(file.Name, token) is { } nameDistance) distance += nameDistance;
            else if ((token.Contains('/') ? SubsequenceDistance(file.RelativePath, token) : FolderDistance(file.Folder, token))
                is { } pathDistance) distance += pathDistance + 40;
            else return null;
        }
        return (5, distance);
    }

    private static int? FolderDistance(string folder, string pattern)
    {
        // A word may abbreviate one folder, but it cannot borrow letters across unrelated path segments.
        int? best = null;
        var remaining = folder.AsSpan();
        while (!remaining.IsEmpty)
        {
            var separator = remaining.IndexOf('/');
            var segment = separator < 0 ? remaining : remaining[..separator];
            if (SubsequenceDistance(segment, pattern) is { } distance && (best is null || distance < best)) best = distance;
            if (separator < 0) break;
            remaining = remaining[(separator + 1)..];
        }
        return best;
    }

    private static int? SubsequenceDistance(ReadOnlySpan<char> text, string pattern)
    {
        var matched = 0;
        var previous = -1;
        var distance = 0;
        for (var index = 0; index < text.Length; index++)
        {
            if (char.ToUpperInvariant(text[index]) != char.ToUpperInvariant(pattern[matched])) continue;
            var boundary = index == 0 || !char.IsLetterOrDigit(text[index - 1]) ||
                char.IsLower(text[index - 1]) && char.IsUpper(text[index]);
            distance += previous < 0 ? index : (index - previous - 1) * 3;
            if (!boundary && previous != index - 1) distance += 2;
            previous = index;
            if (++matched == pattern.Length) return distance;
        }
        return null;
    }
}
