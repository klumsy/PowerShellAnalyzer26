using System.Collections.ObjectModel;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

internal sealed class TraceCaptureList
{
    private readonly ObservableCollection<TracepointHitViewModel> _captures = [];
    private ObservableCollection<TracepointHitViewModel>? _matches;
    private ReadOnlyObservableCollection<TracepointHitViewModel>? _visibleMatches;
    private string[] _terms = [];

    public TraceCaptureList() => All = new(_captures);

    public ReadOnlyObservableCollection<TracepointHitViewModel> All { get; }
    public ReadOnlyObservableCollection<TracepointHitViewModel> Visible => _visibleMatches ?? All;
    public string Filter { get; private set; } = string.Empty;
    public bool IsFiltered => _matches is not null;

    public bool SetFilter(string? value)
    {
        var text = value ?? string.Empty;
        if (string.Equals(Filter, text, StringComparison.Ordinal))
        {
            return false;
        }

        Filter = text;
        var terms = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (!_terms.SequenceEqual(terms, StringComparer.OrdinalIgnoreCase))
        {
            _terms = terms;
            _matches = terms.Length == 0 ? null : new(_captures.Where(Matches));
            _visibleMatches = _matches is null ? null : new(_matches);
        }
        return true;
    }

    public TracepointHitViewModel Append(TracepointHitEvent trace)
    {
        var capture = new TracepointHitViewModel(_captures.Count + 1, trace.Hit, trace.Timestamp);
        _captures.Add(capture);
        if (_matches is not null && Matches(capture))
        {
            _matches.Add(capture);
        }
        return capture;
    }

    public void Clear()
    {
        _captures.Clear();
        _matches?.Clear();
    }

    private bool Matches(TracepointHitViewModel capture)
    {
        foreach (var term in _terms)
        {
            if (!Contains(capture.Description, term) && !Contains(capture.Path, term) &&
                !capture.Values.Any(value => Contains(value.Name, term) || Contains(value.TypeName, term) ||
                    value.IsAvailable && Contains(value.DisplayValue, term)))
            {
                return false;
            }
        }

        return true;

        static bool Contains(string text, string term) => text.Contains(term, StringComparison.OrdinalIgnoreCase);
    }
}
