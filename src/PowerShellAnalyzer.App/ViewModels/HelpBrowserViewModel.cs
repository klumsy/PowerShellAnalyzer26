using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed class HelpBrowserViewModel : ViewModelBase
{
    private const int HistoryLimit = 24;
    private const int VisibleLimit = 240;
    private readonly List<HelpVisit> _visits = [];
    private int _visitIndex = -1;
    private IReadOnlyList<HelpTopic> _catalog = [];
    private IReadOnlyList<HelpTopic> _rows = [];
    private HelpTopic? _selectedTopic;
    private string _filter = string.Empty;
    private string _status = "Load the topic list to browse this runspace.";
    private bool _isOpen;
    private bool _isLoading;
    private int _matchCount;

    internal CancellationTokenSource? Request { get; set; }
    internal bool HasCatalog { get; private set; }

    public bool IsOpen
    {
        get => _isOpen;
        internal set
        {
            if (SetProperty(ref _isOpen, value)) OnPropertyChanged(nameof(ShowArticle));
        }
    }

    public bool ShowArticle => !IsOpen;

    public bool IsLoading
    {
        get => _isLoading;
        internal set => SetProperty(ref _isLoading, value);
    }

    public string Filter
    {
        get => _filter;
        set { if (SetProperty(ref _filter, value ?? string.Empty)) Refilter(); }
    }

    public string Status
    {
        get => _status;
        internal set => SetProperty(ref _status, value);
    }

    public IReadOnlyList<HelpTopic> Rows => _rows;

    public HelpTopic? SelectedTopic
    {
        get => _selectedTopic;
        set => SetProperty(ref _selectedTopic, value);
    }

    public bool CanGoBack => _visitIndex > 0;
    public bool CanGoForward => _visitIndex >= 0 && _visitIndex < _visits.Count - 1;

    internal void ReplaceCatalog(IReadOnlyList<HelpTopic> topics)
    {
        _catalog = topics;
        HasCatalog = true;
        Refilter();
    }

    private void Refilter()
    {
        var terms = Filter.Split((char[]?)null, StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        var exactFilter = Filter.Trim();
        var matching = _catalog.Where(topic => terms.All(term => Contains(topic.Name, term) || Contains(topic.Source, term) ||
            Contains(topic.Kind, term) || Contains(topic.LookupName, term))).ToArray();
        _matchCount = matching.Length;
        var oldSelection = SelectedTopic;
        _rows = matching.OrderByDescending(topic => topic.Name.Equals(exactFilter, StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(topic => exactFilter.Length > 0 && topic.Name.StartsWith(exactFilter, StringComparison.OrdinalIgnoreCase))
            .Take(VisibleLimit).ToArray();
        OnPropertyChanged(nameof(Rows));
        SelectedTopic = _rows.FirstOrDefault(topic => topic == oldSelection) ?? _rows.FirstOrDefault();
        if (!IsLoading) UpdateSummary();
    }

    internal bool Owns(HelpTopic topic) => IsOpen && Rows.Any(row => ReferenceEquals(topic, row));

    internal void UpdateSummary() => Status = _matchCount switch
    {
        0 => "No matching topics. Try a command, module, alias, concept, or provider name.",
        > VisibleLimit => $"Showing {VisibleLimit} of {_matchCount} topics. Filter to narrow the list.",
        1 => "1 matching topic",
        _ => $"{_matchCount} matching topics"
    };

    internal void Visit(HelpContent content, string? parameterName = null)
    {
        if (_visitIndex >= 0 && string.Equals(_visits[_visitIndex].Content.Query, content.Query, StringComparison.OrdinalIgnoreCase))
        {
            _visits[_visitIndex].Content = content;
            _visits[_visitIndex].PendingParameter = parameterName;
            return;
        }
        if (CanGoForward) _visits.RemoveRange(_visitIndex + 1, _visits.Count - _visitIndex - 1);
        if (_visitIndex >= 0) _visits[_visitIndex].PendingParameter = null;
        _visits.Add(new(content) { PendingParameter = parameterName });
        if (_visits.Count > HistoryLimit) _visits.RemoveAt(0);
        _visitIndex = _visits.Count - 1;
        NotifyHistoryChanged();
    }

    internal void UpdateVisit(HelpContent before, HelpContent after)
    {
        if (_visitIndex >= 0 && ReferenceEquals(_visits[_visitIndex].Content, before)) _visits[_visitIndex].Content = after;
    }

    internal HelpContent? Navigate(int direction)
    {
        if (direction < 0 ? !CanGoBack : !CanGoForward) return null;
        _visits[_visitIndex].PendingParameter = null;
        _visitIndex += direction;
        NotifyHistoryChanged();
        return _visits[_visitIndex].Content;
    }

    private HelpVisit? FindCurrentVisit(HelpContent content) =>
        _visitIndex >= 0 && ReferenceEquals(_visits[_visitIndex].Content, content) ? _visits[_visitIndex] : null;

    internal double ReadArticleOffset(HelpContent content) => FindCurrentVisit(content)?.Offset ?? 0;

    internal int FindPendingParameterIndex(HelpContent content)
    {
        if (FindCurrentVisit(content)?.PendingParameter is not { } parameterName) return -1;
        var aliasIndex = -1;
        for (var index = 0; index < content.Parameters.Count; index++)
        {
            var parameter = content.Parameters[index];
            if (string.Equals(parameter.Name, parameterName, StringComparison.OrdinalIgnoreCase)) return index;
            if (parameter.Aliases.Contains(parameterName, StringComparer.OrdinalIgnoreCase))
                aliasIndex = aliasIndex == -1 ? index : -2;
        }
        return aliasIndex >= 0 ? aliasIndex : -1;
    }

    internal void RememberArticleOffset(HelpContent content, double offset)
    {
        if (FindCurrentVisit(content) is { } visit && double.IsFinite(offset))
        {
            visit.Offset = Math.Max(0, offset);
            visit.PendingParameter = null;
        }
    }

    private void NotifyHistoryChanged()
    {
        OnPropertyChanged(nameof(CanGoBack));
        OnPropertyChanged(nameof(CanGoForward));
    }

    private static bool Contains(string text, string term) => text.Contains(term, StringComparison.OrdinalIgnoreCase);

    private sealed class HelpVisit(HelpContent content)
    {
        public HelpContent Content { get; set; } = content;
        public double Offset { get; set; }
        public string? PendingParameter { get; set; }
    }
}
