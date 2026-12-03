using System.Globalization;

namespace PowerShellAnalyzer.App.ViewModels;

internal sealed record PaletteAction(string Id, string Group, string Title, string Shortcut, string Keywords,
    Func<bool> CanInvoke, Action Invoke, bool RequiresUnchangedDraft = false);

internal sealed record PaletteMatch(PaletteAction Action, bool Available)
{
    public string Title => Action.Title;
    public string Group => Action.Group;
    public string Shortcut => Action.Shortcut;
    public bool HasShortcut => Shortcut.Length != 0;
    public bool IsUnavailable => !Available;
    public string AccessibleName => Available ? $"{Group}: {Title}" : $"{Group}: {Title} (unavailable)";
}

internal sealed class CommandPaletteViewModel : ViewModelBase
{
    private readonly IReadOnlyList<PaletteAction> _actions;
    private readonly IReadOnlyDictionary<string, long> _recent;
    private string _query = string.Empty;
    private IReadOnlyList<PaletteMatch> _matches = [];
    private PaletteMatch? _selected;

    internal CommandPaletteViewModel(IReadOnlyList<PaletteAction> actions, IReadOnlyDictionary<string, long> recent)
    {
        _actions = actions;
        _recent = recent;
        Refresh(keepSelection: false);
    }

    public string Query
    {
        get => _query;
        set
        {
            if (SetProperty(ref _query, value ?? string.Empty)) Refresh(keepSelection: false);
        }
    }

    public IReadOnlyList<PaletteMatch> Matches => _matches;
    public bool HasMatches => Matches.Count > 0;

    public PaletteMatch? Selected
    {
        get => _selected;
        set
        {
            if (!SetProperty(ref _selected, value)) return;
            OnPropertyChanged(nameof(CanRun));
            OnPropertyChanged(nameof(Status));
        }
    }

    public bool CanRun => Selected is { Available: true };
    public string Status => !HasMatches ? "No commands match your search."
        : Selected is { IsUnavailable: true } ? "This command is unavailable in the current context."
        : Matches.Count == 1 ? "1 command" : $"{Matches.Count.ToString(CultureInfo.CurrentCulture)} commands";

    internal PaletteAction? ResolveSelected()
    {
        if (Selected is not { Action: var action, Available: var wasAvailable }) return null;
        if (wasAvailable && action.CanInvoke()) return action;
        Refresh(keepSelection: true);
        return null;
    }

    private void Refresh(bool keepSelection)
    {
        var previous = keepSelection ? Selected?.Action.Id : null;
        var terms = Query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var phrase = string.Join(' ', terms);
        var matches = _actions.Select(action => (Action: action, Score: Score(action, phrase, terms)))
            .Where(row => row.Score >= 0)
            .Select(row => (Match: new PaletteMatch(row.Action, row.Action.CanInvoke()), row.Score))
            .OrderByDescending(row => row.Score)
            .ThenByDescending(row => row.Match.Available)
            .ThenByDescending(row => _recent.GetValueOrDefault(row.Match.Action.Id))
            .ThenBy(row => row.Match.Group, StringComparer.OrdinalIgnoreCase)
            .ThenBy(row => row.Match.Title, StringComparer.OrdinalIgnoreCase)
            .Select(row => row.Match).ToArray();
        _matches = matches;
        OnPropertyChanged(nameof(Matches));
        OnPropertyChanged(nameof(HasMatches));
        Selected = (previous is not null ? matches.FirstOrDefault(row => row.Action.Id == previous) : null) ?? matches.FirstOrDefault();
        OnPropertyChanged(nameof(Status));
    }

    private static int Score(PaletteAction action, string phrase, string[] terms)
    {
        const StringComparison comparison = StringComparison.OrdinalIgnoreCase;
        if (terms.Length == 0) return 0;
        var title = action.Title.TrimEnd('.');
        if (title.Equals(phrase, comparison)) return 500;
        if (title.StartsWith(phrase, comparison)) return 400;
        if (title.Contains(phrase, comparison)) return 300;

        var words = SplitWords(title);
        var extra = SplitWords(action.Group + " " + action.Keywords);
        var score = 0;
        foreach (var term in terms)
        {
            if (words.Any(word => word.StartsWith(term, comparison))) score += 4;
            else if (title.Contains(term, comparison)) score += 3;
            else if (extra.Any(word => word.StartsWith(term, comparison))) score += 2;
            else if (words.Length > 1 && term.Length > 1 && new string(words.Select(word => word[0]).ToArray()).StartsWith(term, comparison)) score++;
            else return -1;
        }
        return 100 + score;
    }

    private static string[] SplitWords(string text) => text.Split([' ', '-', '/', '(', ')', '.'], StringSplitOptions.RemoveEmptyEntries);
}
