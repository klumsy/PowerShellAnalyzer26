using CommunityToolkit.Mvvm.ComponentModel;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

internal sealed record ResultChartColumn(string? Key, string Name);
internal sealed record ResultChartSettings(string? LabelColumn, string[] Measures, ChartBubbleColumns? Bubble = null);

internal sealed class ResultChartDraft : ViewModelBase
{
    private ResultChartColumn? _label;
    private ResultChartMeasure? _horizontal;
    private ResultChartMeasure? _vertical;
    private ResultChartMeasure? _size;
    private readonly IReadOnlyList<ResultTableRow> _sample;
    private bool _useBubble;

    internal ResultChartDraft(string scope, int total, IReadOnlyList<ResultTableRow> sample, IReadOnlyList<string> columns,
        bool isSelection = false)
    {
        Scope = scope;
        _sample = sample;
        var rowKind = isSelection ? "selected rows" : "matching rows";
        Coverage = sample.Count == total ? $"{total:N0} {rowKind}" : $"First {sample.Count:N0} of {total:N0} {rowKind}";
        SourceNotice = isSelection ? "Uses only the selected rows, in grid order. The pipeline does not run again."
            : "Uses captured values in grid order, including collapsed rows. The pipeline does not run again.";
        Labels = [new(null, "Original output number"), .. columns.Select(key => new ResultChartColumn(key, ResultTableColumn.Label(key)))];
        _label = Labels.FirstOrDefault(column => string.Equals(column.Key, "Name", StringComparison.OrdinalIgnoreCase)) ?? Labels[0];
        Measures = columns.Where(column => sample.Any(row => row.GetCapturedChartNumber(column) is not null))
            .Select(column => new ResultChartMeasure(column, NotifyValidation)).ToArray();
        if (Measures.FirstOrDefault(item => !string.Equals(item.Key, "Id", StringComparison.OrdinalIgnoreCase)) is { } first)
            first.Included = true;
        else if (Measures.Count != 0)
            Measures[0].Included = true;
        if (CanUseBubble)
        {
            _horizontal = Measures[0];
            _vertical = Measures[1];
            _size = Measures[2];
        }
    }

    public string Scope { get; }
    public string Coverage { get; }
    public string SourceNotice { get; }
    public IReadOnlyList<ResultChartColumn> Labels { get; }
    public IReadOnlyList<ResultChartMeasure> Measures { get; }
    public bool CanUseBubble => Measures.Count >= 3;
    public bool UseBubble
    {
        get => _useBubble;
        set { if (SetProperty(ref _useBubble, value && CanUseBubble)) NotifyValidation(); }
    }
    public ResultChartMeasure? Horizontal
    {
        get => _horizontal;
        set { if (SetProperty(ref _horizontal, value)) NotifyValidation(); }
    }
    public ResultChartMeasure? Vertical
    {
        get => _vertical;
        set { if (SetProperty(ref _vertical, value)) NotifyValidation(); }
    }
    public ResultChartMeasure? Size
    {
        get => _size;
        set { if (SetProperty(ref _size, value)) NotifyValidation(); }
    }

    private ChartBubbleColumns? GetBubbleColumns() => Horizontal is { Key: var x } && Vertical is { Key: var y } &&
        Size is { Key: var size } && x != y && x != size && y != size &&
        _sample.Any(row => row.GetCapturedChartNumber(x) is not null && row.GetCapturedChartNumber(y) is not null &&
            row.GetCapturedChartNumber(size) is > 0) ? new(x, y, size) : null;

    public bool HasValidMeasures => UseBubble ? GetBubbleColumns() is not null : Measures.Count(item => item.Included) is >= 1 and <= 4;
    public string MeasureNotice => UseBubble
        ? HasValidMeasures ? "Plots rows with both coordinates and a positive size." : "Choose three different columns with at least one positive-size point."
        : Measures.Count == 0 ? "No displayed column has a captured number in these rows."
            : HasValidMeasures ? "Missing values remain gaps, not zeroes." : "Select one to four numeric columns.";

    public ResultChartColumn? Label
    {
        get => _label;
        set => SetProperty(ref _label, value);
    }

    internal ResultChartSettings? CreateSettings() => UseBubble
        ? GetBubbleColumns() is { } bubble ? new(Label?.Key, [], bubble) : null
        : HasValidMeasures ? new(Label?.Key, Measures.Where(item => item.Included).Select(item => item.Key).ToArray()) : null;

    private void NotifyValidation()
    {
        OnPropertyChanged(nameof(HasValidMeasures));
        OnPropertyChanged(nameof(MeasureNotice));
    }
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
