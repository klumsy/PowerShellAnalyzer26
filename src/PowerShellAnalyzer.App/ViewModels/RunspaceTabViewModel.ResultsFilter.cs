namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class RunspaceTabViewModel
{
    private GroupedResultFilter? _groupedFilter;

    public bool HasGroupedResultFilter => _groupedFilter is not null;
    internal bool KeepGroupedResultFilter { get; set; }
    internal HashSet<ResultGroupPath>? GroupedFilterExpansion { get; set; }

    internal GroupedResultFilter? GroupedFilter
    {
        get => _groupedFilter;
        set
        {
            if (SetProperty(ref _groupedFilter, value))
            {
                OnPropertyChanged(nameof(HasGroupedResultFilter));
            }
        }
    }
}
