using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed class SnippetImportReview : ViewModelBase
{
    internal SnippetImportReview(IReadOnlyList<SnippetExchangeEntry> parsed, HashSet<string> existing, int capacity)
    {
        Capacity = capacity;
        var remaining = capacity;
        Rows = parsed.Select(item =>
        {
            var issue = item.Issue ?? (existing.Contains(item.Name) ? "Name already in the library." : null);
            var row = new SnippetImportRow(item, issue);
            if (row.CanImport && remaining > 0)
            {
                row.IsIncluded = true;
                remaining--;
            }
            row.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName != nameof(SnippetImportRow.IsIncluded)) return;
                OnPropertyChanged(nameof(CanConfirm));
                OnPropertyChanged(nameof(Summary));
            };
            return row;
        }).ToArray();
    }

    public IReadOnlyList<SnippetImportRow> Rows { get; }
    public int Capacity { get; }
    private int SelectedCount => Rows.Count(row => row.IsIncluded);
    public bool CanConfirm => SelectedCount > 0 && SelectedCount <= Capacity;
    public string Summary => $"{SelectedCount} selected | {Rows.Count(row => !row.CanImport)} skipped | {Capacity} available slots";
}

public sealed class SnippetImportRow : ViewModelBase
{
    private bool _included;

    internal SnippetImportRow(SnippetExchangeEntry item, string? issue)
    {
        Name = item.Name;
        Definition = item.Definition;
        Issue = issue;
        Preview = item.Preview;
        Status = Issue ?? (item.FieldCount == 0 ? "Plain insertion" : $"{item.FieldCount} editable field(s)");
    }

    public string Name { get; }
    internal SnippetDefinition? Definition { get; }
    internal string? Issue { get; }
    public bool CanImport => Issue is null && Definition is not null;
    public string Status { get; }
    public string Preview { get; }
    public bool IsIncluded
    {
        get => _included;
        set { if (CanImport) SetProperty(ref _included, value); }
    }
}
