using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

internal sealed record QuickOpenSymbolSource(string Text, IReadOnlyList<SourceSymbol> Symbols, string? Notice, Func<bool> IsCurrent);
internal sealed record QuickOpenSymbolTarget(QuickOpenSymbolSource Source, SourceSymbol Symbol);

public sealed partial class WorkspaceQuickOpenViewModel
{
    private readonly Func<string, Func<bool>, CancellationToken, Task<QuickOpenSymbolSource?>> _readSymbols;
    private QuickOpenSymbolSource? _symbolSource;
    private string? _symbolQuery;
    private string? _symbolFileQuery;
    private IReadOnlyList<SourceSymbol> _symbolMatches = [];
    private SourceSymbol? _selectedSymbol;

    public bool IsPickingSymbol => _symbolSource is not null;
    public string ResultsHeading => IsPickingSymbol ? $"Symbols in {SelectedFile?.Name}" : "Workspace files";
    public string OpenLabel => _symbolQuery is not null && !IsPickingSymbol ? "Find Symbol" : "Open";
    public IReadOnlyList<SourceSymbol> SymbolMatches
    {
        get => _symbolMatches;
        private set => SetProperty(ref _symbolMatches, value);
    }

    public SourceSymbol? SelectedSymbol
    {
        get => _selectedSymbol;
        set
        {
            if (SetProperty(ref _selectedSymbol, value))
            {
                _selectionRevision++;
                OnPropertyChanged(nameof(CanOpen));
            }
        }
    }

    private void SetSymbolSource(QuickOpenSymbolSource? source)
    {
        if (!ReferenceEquals(_symbolSource, source))
        {
            _symbolSource = source;
            OnPropertyChanged(nameof(IsPickingSymbol));
            OnPropertyChanged(nameof(ResultsHeading));
            UpdateSymbolMatches();
        }
        OnPropertyChanged(nameof(OpenLabel));
        OnPropertyChanged(nameof(CanOpen));
    }

    private void UpdateSymbolMatches()
    {
        if (_symbolSource is not { } source || _symbolQuery is not { } query)
        {
            SymbolMatches = [];
            SelectedSymbol = null;
            return;
        }

        var matches = source.Symbols.Where(symbol => symbol.DisplayName.Contains(query, StringComparison.OrdinalIgnoreCase))
            .OrderBy(symbol => Rank(symbol, query))
            .ThenBy(symbol => symbol.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(symbol => symbol.Offset)
            .Take(MaxMatches + 1).ToArray();
        SymbolMatches = matches.Take(MaxMatches).ToArray();
        SelectedSymbol = SymbolMatches.FirstOrDefault();
        Status = matches.Length switch
        {
            0 => source.Notice ?? $"No matching symbols in {SelectedFile?.Name}.",
            > MaxMatches => $"Showing the first {MaxMatches} symbols. Type after @ to narrow the list.",
            1 => $"1 symbol in {SelectedFile?.Name}.",
            _ => $"{matches.Length} symbols in {SelectedFile?.Name}. Choose a declaration or refine after @."
        };
        if (matches.Length > 0 && source.Notice is { } notice) Status += $" {notice}";

        static int Rank(SourceSymbol symbol, string prefix) =>
            symbol.DisplayName.Equals(prefix, StringComparison.OrdinalIgnoreCase) || symbol.Name.Equals(prefix, StringComparison.OrdinalIgnoreCase) ? 0 :
            symbol.DisplayName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) || symbol.Name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ? 1 : 2;
    }
}
