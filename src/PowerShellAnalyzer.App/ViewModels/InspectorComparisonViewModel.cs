using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed class InspectorComparisonViewModel(
    CapturedPropertyComparison.Snapshot baseline,
    CapturedPropertyComparison.Snapshot current,
    IReadOnlyList<CapturedPropertyComparison.Row> rows,
    bool isResultComparison = false) : ViewModelBase
{
    private readonly IReadOnlyList<CapturedPropertyComparison.Row> _differences = rows
        .Where(static row => row.Kind != CapturedPropertyComparison.Difference.SameDisplay).ToArray();
    private bool _showSameDisplay;
    private string _filter = "";
    private IReadOnlyList<CapturedPropertyComparison.Row>? _filtered;

    public string BaselineLabel => baseline.Label;
    public bool IsResultComparison => isResultComparison;
    public string SourceHeading => IsResultComparison ? "RESULTS / COMPARE" : "PROPERTIES / COMPARE";
    public string BaselineType => baseline.TypeLabel;
    public string BaselineTypeCaption => TypeCaption(baseline);
    public string CurrentLabel => current.Label;
    public string CurrentType => current.TypeLabel;
    public string CurrentTypeCaption => TypeCaption(current);
    public bool HasNestedPaths { get; } = rows.Any(row => row.IsNested || row.CoverageNotice is not null);
    public bool ShowFilter => HasNestedPaths || IsResultComparison;
    public string Coverage => !baseline.HasCompleteProperties || !current.HasCompleteProperties
        ? "Some properties were not captured. Missing values on a partial side are not assumed absent."
        : "Only captured values are compared. Array slots are matched by index.";

    public string Summary { get; } = $"{rows.Count(row => row.IsChanged)} changed  /  {rows.Count(row => row.IsAdded)} added  /  " +
        $"{rows.Count(row => row.IsRemoved)} removed  /  {rows.Count(row => row.Kind == CapturedPropertyComparison.Difference.Unavailable)} unavailable";

    public bool ShowSameDisplay
    {
        get => _showSameDisplay;
        set
        {
            if (SetProperty(ref _showSameDisplay, value))
                UpdateVisibleRows();
        }
    }

    public string Filter
    {
        get => _filter;
        set
        {
            if (SetProperty(ref _filter, value ?? "")) UpdateVisibleRows();
        }
    }

    public IReadOnlyList<CapturedPropertyComparison.Row> VisibleRows => _filtered ?? (ShowSameDisplay ? rows : _differences);
    public bool IsEmpty => VisibleRows.Count == 0;
    public string VisibleCount => $"{VisibleRows.Count} shown";
    public string EmptyMessage => _filtered is not null ? "No captured comparisons match the filter."
        : "No differences in the captured display.";

    private static string TypeCaption(CapturedPropertyComparison.Snapshot snapshot)
    {
        var type = snapshot.TypeName;
        if (!type.Contains('[')) type = type[(type.LastIndexOf('.') + 1)..];
        return snapshot.IsPreview ? $"{type} (preview)" : type;
    }

    private void UpdateVisibleRows()
    {
        var query = Filter.Trim();
        _filtered = query.Length == 0 ? null : (ShowSameDisplay ? rows : _differences).Where(row =>
            row.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
            row.Path.Contains(query, StringComparison.OrdinalIgnoreCase) ||
            (row.BaselineScalar?.Text ?? row.BaselineValue).Contains(query, StringComparison.OrdinalIgnoreCase) ||
            (row.CurrentScalar?.Text ?? row.CurrentValue).Contains(query, StringComparison.OrdinalIgnoreCase)).ToArray();
        OnPropertyChanged(nameof(VisibleRows));
        OnPropertyChanged(nameof(VisibleCount));
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(EmptyMessage));
    }
}
