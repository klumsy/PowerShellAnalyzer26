using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed class WorkspaceSymbolsViewModel : ViewModelBase, IDisposable
{
    private const int MaxVisible = 250;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly Func<CancellationToken, Task<WorkspaceSymbolSnapshot>> _build;
    private readonly Func<WorkspaceSymbolEntry, CancellationToken, Task<WorkspaceSymbolNavigation?>> _open;
    private WorkspaceSymbolSnapshot? _snapshot;
    private bool _busy;
    private bool _disposed;
    private bool _currentFileOnly;
    private string _query = string.Empty;
    private string _countLabel = string.Empty;
    private string _feedback = string.Empty;
    private IReadOnlyList<WorkspaceSymbolEntry> _visible = [];
    private WorkspaceSymbolEntry? _selected;

    internal WorkspaceSymbolsViewModel(bool hasRoot, bool hasCurrentFile,
        Func<CancellationToken, Task<WorkspaceSymbolSnapshot>> build,
        Func<WorkspaceSymbolEntry, CancellationToken, Task<WorkspaceSymbolNavigation?>> open)
    {
        ScopeLabel = hasRoot ? "Workspace and open tabs" : "Open tabs";
        HasCurrentFile = hasCurrentFile;
        _build = build;
        _open = open;
    }

    public string ScopeLabel { get; }
    public bool HasCurrentFile { get; }
    public IReadOnlyList<WorkspaceSymbolEntry> VisibleEntries
    {
        get => _visible;
        private set => SetProperty(ref _visible, value);
    }
    public string CountLabel { get => _countLabel; private set => SetProperty(ref _countLabel, value); }
    public string Feedback
    {
        get => _feedback;
        private set
        {
            if (SetProperty(ref _feedback, value)) OnPropertyChanged(nameof(HasFeedback));
        }
    }
    public bool HasFeedback => Feedback.Length > 0;
    public bool CanRefresh => !_busy;
    public bool CanGoTo => !_busy && Selected is not null;

    public WorkspaceSymbolEntry? Selected
    {
        get => _selected;
        set
        {
            if (SetProperty(ref _selected, value)) OnPropertyChanged(nameof(CanGoTo));
        }
    }

    public string Query
    {
        get => _query;
        set
        {
            if (SetProperty(ref _query, value ?? string.Empty)) Filter();
        }
    }

    public bool CurrentFileOnly
    {
        get => _currentFileOnly;
        set
        {
            if (SetProperty(ref _currentFileOnly, value)) Filter();
        }
    }

    internal async Task RefreshAsync()
    {
        if (_busy || _disposed) return;
        var token = _lifetime.Token;
        SetBusy(true);
        _snapshot = null;
        Filter();
        Feedback = "Reading PowerShell declarations...";
        try
        {
            var snapshot = await _build(token);
            if (_disposed) return;
            _snapshot = snapshot;
            Filter();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            if (!_disposed) Feedback = $"Could not read symbols: {error.Message}";
        }
        finally
        {
            if (!_disposed) SetBusy(false);
        }
    }

    internal async Task<WorkspaceSymbolNavigation?> OpenAsync(object? item)
    {
        if (_busy || _disposed || item is not WorkspaceSymbolEntry entry ||
            !VisibleEntries.Any(candidate => ReferenceEquals(candidate, entry)))
            return null;
        var token = _lifetime.Token;
        SetBusy(true);
        try
        {
            var navigation = await _open(entry, token);
            if (_disposed) return null;
            if (navigation is null) Feedback = "The source changed or is unavailable. Refresh symbols and try again.";
            return navigation;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { return null; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            if (!_disposed) Feedback = "Could not open the source. Refresh symbols and try again.";
            return null;
        }
        finally
        {
            if (!_disposed) SetBusy(false);
        }
    }

    private void Filter()
    {
        var terms = Query.Split((char[]?)null, StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        var matches = (_snapshot?.Entries ?? []).Where(entry => (!CurrentFileOnly || entry.Buffer?.IsCurrent == true) &&
            terms.All(term => entry.Symbol.DisplayName.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                entry.DisplayPath.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                entry.Symbol.Kind.ToString().Contains(term, StringComparison.OrdinalIgnoreCase))).ToArray();
        var preferred = Selected;
        VisibleEntries = (terms.Length == 1
            ? matches.OrderBy(entry => entry.Symbol.Name.Equals(terms[0], StringComparison.OrdinalIgnoreCase) ? 0 :
                entry.Symbol.Name.StartsWith(terms[0], StringComparison.OrdinalIgnoreCase) ? 1 : 2)
            : matches.AsEnumerable()).Take(MaxVisible).ToArray();
        Selected = VisibleEntries.FirstOrDefault(entry => ReferenceEquals(entry, preferred)) ?? VisibleEntries.FirstOrDefault();
        CountLabel = matches.Length > MaxVisible ? $"{MaxVisible} of {matches.Length} symbols" : $"{matches.Length} symbols";
        Feedback = _snapshot is null ? (_busy ? "Reading PowerShell declarations..." : string.Empty) :
            matches.Length == 0 ? "No symbols match this search." : string.Empty;
        if (_snapshot is { } snapshot && (snapshot.LimitReached || snapshot.SkippedSources > 0))
        {
            var note = snapshot.LimitReached ? "The index reached its workspace safety limit." : string.Empty;
            if (snapshot.SkippedSources > 0) note = $"{note} Unavailable or guarded sources: {snapshot.SkippedSources}.".Trim();
            Feedback = $"{Feedback} {note}".Trim();
        }
    }

    private void SetBusy(bool busy)
    {
        _busy = busy;
        OnPropertyChanged(nameof(CanGoTo));
        OnPropertyChanged(nameof(CanRefresh));
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _lifetime.Cancel();
        _lifetime.Dispose();
    }
}
