using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed class InspectorComparisonViewModel(
    CapturedPropertyComparison.Snapshot baseline,
    CapturedPropertyComparison.Snapshot current,
    IReadOnlyList<CapturedPropertyComparison.Row> rows) : ViewModelBase
{
    private readonly IReadOnlyList<CapturedPropertyComparison.Row> _differences = rows
        .Where(static row => row.Kind != CapturedPropertyComparison.Difference.SameDisplay).ToArray();
    private bool _showSameDisplay;

    public string BaselineLabel => baseline.Label;
    public string BaselineType => baseline.TypeLabel;
    public string CurrentLabel => current.Label;
    public string CurrentType => current.TypeLabel;

    public string Summary { get; } = $"{rows.Count(row => row.IsChanged)} changed  /  {rows.Count(row => row.IsAdded)} added  /  " +
        $"{rows.Count(row => row.IsRemoved)} removed  /  {rows.Count(row => row.Kind == CapturedPropertyComparison.Difference.Unavailable)} unavailable";

    public bool ShowSameDisplay
    {
        get => _showSameDisplay;
        set
        {
            if (SetProperty(ref _showSameDisplay, value))
            {
                OnPropertyChanged(nameof(VisibleRows));
                OnPropertyChanged(nameof(IsEmpty));
            }
        }
    }

    public IReadOnlyList<CapturedPropertyComparison.Row> VisibleRows => ShowSameDisplay ? rows : _differences;
    public bool IsEmpty => VisibleRows.Count == 0;
}
