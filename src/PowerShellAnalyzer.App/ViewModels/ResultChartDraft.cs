using CommunityToolkit.Mvvm.ComponentModel;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

internal sealed record ResultChartColumn(string? Key, string Name);
internal sealed record ResultChartSettings(string? LabelColumn, string[] Measures);

internal sealed class ResultChartDraft : ViewModelBase
{
    private ResultChartColumn? _label;

    internal ResultChartDraft(string scope, int total, IReadOnlyList<ResultTableRow> sample, IReadOnlyList<string> columns,
        bool isSelection = false)
    {
        Scope = scope;
        var rowKind = isSelection ? "selected rows" : "matching rows";
        Coverage = sample.Count == total ? $"{total:N0} {rowKind}" : $"First {sample.Count:N0} of {total:N0} {rowKind}";
        SourceNotice = isSelection ? "Uses only the selected rows, in grid order. The pipeline does not run again."
            : "Uses captured values in grid order, including collapsed rows. The pipeline does not run again.";
        Labels = [new(null, "Original output number"), .. columns.Select(key => new ResultChartColumn(key, ResultTableColumn.Label(key)))];
        _label = Labels.FirstOrDefault(column => string.Equals(column.Key, "Name", StringComparison.OrdinalIgnoreCase)) ?? Labels[0];
        Measures = columns.Where(column => sample.Any(row => row.GetCapturedChartNumber(column) is not null))
            .Select(column => new ResultChartMeasure(column, () =>
            {
                OnPropertyChanged(nameof(HasValidMeasures));
                OnPropertyChanged(nameof(MeasureNotice));
            })).ToArray();
        if (Measures.FirstOrDefault(item => !string.Equals(item.Key, "Id", StringComparison.OrdinalIgnoreCase)) is { } first)
            first.Included = true;
        else if (Measures.Count != 0)
            Measures[0].Included = true;
    }

    public string Scope { get; }
    public string Coverage { get; }
    public string SourceNotice { get; }
    public IReadOnlyList<ResultChartColumn> Labels { get; }
    public IReadOnlyList<ResultChartMeasure> Measures { get; }
    public bool HasValidMeasures => Measures.Count(item => item.Included) is >= 1 and <= 4;
    public string MeasureNotice => Measures.Count == 0 ? "No displayed column has a captured number in these rows."
        : HasValidMeasures ? "Missing values remain gaps, not zeroes." : "Select one to four numeric columns.";

    public ResultChartColumn? Label
    {
        get => _label;
        set => SetProperty(ref _label, value);
    }

    internal ResultChartSettings? CreateSettings() => HasValidMeasures
        ? new(Label?.Key, Measures.Where(item => item.Included).Select(item => item.Key).ToArray()) : null;
}

internal sealed class ResultChartMeasure(string key, Action changed) : ObservableObject
{
    private bool _included;
    public string Key { get; } = key;
    public string Name => ResultTableColumn.Label(Key);
    public bool Included
    {
        get => _included;
        set
        {
            if (SetProperty(ref _included, value)) changed();
        }
    }
}
