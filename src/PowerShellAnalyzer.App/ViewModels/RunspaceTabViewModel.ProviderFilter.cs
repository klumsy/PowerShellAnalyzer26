using Avalonia.Collections;

namespace PowerShellAnalyzer.App.ViewModels;

public partial class RunspaceTabViewModel
{
    private bool _isProviderChildFilterOpen;
    private string _providerChildFilterText = string.Empty;

    public DataGridCollectionView ProviderChildrenView { get; }

    public bool IsProviderChildFilterOpen
    {
        get => _isProviderChildFilterOpen;
        internal set => SetProperty(ref _isProviderChildFilterOpen, value);
    }

    public string ProviderChildFilterText
    {
        get => _providerChildFilterText;
        set
        {
            if (!SetProperty(ref _providerChildFilterText, value ?? string.Empty)) return;
            var query = _providerChildFilterText.Trim();
            if (SelectedProviderChild is { } child && !MatchesProviderChild(child, query)) SelectedProviderChild = null;
            ProviderChildrenView.Filter = query.Length == 0 ? null :
                entry => entry is ProviderItemViewModel item && MatchesProviderChild(item, query);
            NotifyProviderChildFilterCounts();
        }
    }

    public string ProviderChildFilterCount => $"{ProviderChildrenView.Count}/{ProviderChildren.Count}";
    public bool HasNoProviderChildMatches => ProviderChildren.Count > 0 && ProviderChildrenView.Count == 0;

    private void NotifyProviderChildFilterCounts()
    {
        OnPropertyChanged(nameof(ProviderChildFilterCount));
        OnPropertyChanged(nameof(HasNoProviderChildMatches));
    }

    internal bool HasVisibleProviderChild(ProviderItemViewModel child) =>
        ProviderChildren.Contains(child) && MatchesProviderChild(child, _providerChildFilterText.Trim());

    internal void CloseProviderChildFilter()
    {
        IsProviderChildFilterOpen = false;
        ProviderChildFilterText = string.Empty;
    }

    private static bool MatchesProviderChild(ProviderItemViewModel child, string query) =>
        !child.IsPlaceholder && (query.Length == 0 ||
            child.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
            child.ItemKind.Contains(query, StringComparison.OrdinalIgnoreCase));
}
