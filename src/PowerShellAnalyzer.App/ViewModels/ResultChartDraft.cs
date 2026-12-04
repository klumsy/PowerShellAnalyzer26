using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

internal sealed record ResultChartColumn(string? Key, string Name);
internal sealed record ResultChartSettings(string? LabelColumn, string[] Measures, ChartBubbleColumns? Bubble, int WindowOffset);

internal sealed class ResultChartDraft : ViewModelBase
{
    private ResultChartColumn? _label;
    private ResultChartMeasure? _horizontal;
    private ResultChartMeasure? _vertical;
    private ResultChartMeasure? _size;
    private readonly string _rowKind;
    private readonly Func<int, ResultTableRow[]> _readWindow;
    private readonly ResultChartMeasure[] _columns;
    private string _startRow = "1";
    private bool _validStart = true;
    private bool _updatingMeasures;
    private bool _useBubble;

    internal ResultChartDraft(string scope, int total, IReadOnlyList<string> columns, Func<int, ResultTableRow[]> readWindow,
        bool isSelection = false)
    {
        Scope = scope;
        Total = total;
        _readWindow = readWindow;
        _rowKind = isSelection ? "selected rows" : "matching rows";
        SourceNotice = isSelection ? "Uses only the selected rows, in grid order. The pipeline does not run again."
            : "Uses captured values in grid order, including collapsed rows. The pipeline does not run again.";
        Labels = [new(null, "Original output number"), .. columns.Select(key => new ResultChartColumn(key, ResultTableColumn.Label(key)))];
        _label = Labels.FirstOrDefault(column => string.Equals(column.Key, "Name", StringComparison.OrdinalIgnoreCase)) ?? Labels[0];
        _columns = columns.Select(column => new ResultChartMeasure(column, NotifyValidation)).ToArray();
        ReadWindow(0);
        if (Measures.FirstOrDefault(item => !string.Equals(item.Key, "Id", StringComparison.OrdinalIgnoreCase)) is { } first)
            first.Included = true;
        else if (Measures.Count != 0)
            Measures[0].Included = true;
    }

    public string Scope { get; }
    public int Total { get; }
    internal int WindowOffset { get; private set; }
    internal IReadOnlyList<ResultTableRow> Sample { get; private set; } = [];
    public bool HasMultipleWindows => Total > IChartProjectionService.SampleLimit;
    public bool CanMovePrevious => WindowOffset > 0;
    public bool CanMoveNext => WindowOffset + Sample.Count < Total;
    public string Coverage => Sample.Count == Total ? $"{Total:N0} {_rowKind}"
        : $"Rows {WindowOffset + 1:N0}-{WindowOffset + Sample.Count:N0} of {Total:N0} {_rowKind}";
    public string StartRow
    {
        get => _startRow;
        set
        {
            if (!SetProperty(ref _startRow, value)) return;
            _validStart = int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var index) && index >= 1 && index <= Total;
            if (_validStart && index - 1 != WindowOffset) ReadWindow(index - 1);
            else NotifyValidation();
        }
    }

    internal void MoveWindow(int direction)
    {
        if (direction < 0 && CanMovePrevious)
            StartRow = (Math.Max(0, WindowOffset - IChartProjectionService.SampleLimit) + 1).ToString(CultureInfo.InvariantCulture);
        else if (direction > 0 && CanMoveNext)
            StartRow = (WindowOffset + Sample.Count + 1).ToString(CultureInfo.InvariantCulture);
    }

    private void ReadWindow(int offset)
    {
        WindowOffset = offset;
        Sample = _readWindow(offset);
        foreach (var column in _columns)
            column.RefreshAvailability(Sample.Any(row => row.GetCapturedChartNumber(column.Key) is not null));
        var measures = _columns.Where(column => column.WasAvailable).ToArray();
        if (!Measures.SequenceEqual(measures))
        {
            _updatingMeasures = true;
            Measures = measures;
            OnPropertyChanged(nameof(Measures));
            _updatingMeasures = false;
        }
        if (CanUseBubble && _horizontal is null && _vertical is null && _size is null)
            (_horizontal, _vertical, _size) = (Measures[0], Measures[1], Measures[2]);
        OnPropertyChanged(nameof(Horizontal));
        OnPropertyChanged(nameof(Vertical));
        OnPropertyChanged(nameof(Size));
        OnPropertyChanged(nameof(CanUseBubble));
        OnPropertyChanged(nameof(Coverage));
        OnPropertyChanged(nameof(CanMovePrevious));
        OnPropertyChanged(nameof(CanMoveNext));
        NotifyValidation();
    }

    public string SourceNotice { get; }
    public IReadOnlyList<ResultChartColumn> Labels { get; }
    public IReadOnlyList<ResultChartMeasure> Measures { get; private set; } = [];
    public bool CanUseBubble => Measures.Count >= 3;
    public bool UseBubble
    {
        get => _useBubble;
        set { if (SetProperty(ref _useBubble, value && CanUseBubble)) NotifyValidation(); }
    }
    public ResultChartMeasure? Horizontal
    {
        get => _horizontal;
        set { if (!_updatingMeasures && SetProperty(ref _horizontal, value)) NotifyValidation(); }
    }
    public ResultChartMeasure? Vertical
    {
        get => _vertical;
        set { if (!_updatingMeasures && SetProperty(ref _vertical, value)) NotifyValidation(); }
    }
    public ResultChartMeasure? Size
    {
        get => _size;
        set { if (!_updatingMeasures && SetProperty(ref _size, value)) NotifyValidation(); }
    }

    private ChartBubbleColumns? GetBubbleColumns() => Horizontal is { Key: var x } && Vertical is { Key: var y } &&
        Size is { Key: var size } && x != y && x != size && y != size &&
        Sample.Any(row => row.GetCapturedChartNumber(x) is not null && row.GetCapturedChartNumber(y) is not null &&
            row.GetCapturedChartNumber(size) is > 0) ? new(x, y, size) : null;

    public bool HasValidMeasures => _validStart && (UseBubble ? GetBubbleColumns() is not null :
        Measures.Count(item => item.Included) is >= 1 and <= 4 && Measures.Any(item => item.Included && item.IsAvailable));
    public string MeasureNotice => !_validStart ? $"Enter a starting row from 1 to {Total:N0}." : UseBubble
        ? HasValidMeasures ? "Plots rows with both coordinates and a positive size." : "Choose three different columns with at least one positive-size point."
        : Measures.All(item => !item.IsAvailable) ? "No displayed column has a captured number in these rows."
        : HasValidMeasures ? "Missing values remain gaps, not zeroes." : "Select one to four columns, with a number in at least one selected column.";

    public ResultChartColumn? Label
    {
        get => _label;
        set => SetProperty(ref _label, value);
    }

    internal ResultChartSettings? CreateSettings() => !HasValidMeasures ? null : UseBubble
        ? new(Label?.Key, [], GetBubbleColumns(), WindowOffset)
        : new(Label?.Key, Measures.Where(item => item.Included).Select(item => item.Key).ToArray(), null, WindowOffset);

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
    public string DisplayName => IsAvailable ? Name : $"{Name} (no values)";
    public bool IsAvailable { get; private set; }
    internal bool WasAvailable { get; private set; }
    internal void RefreshAvailability(bool available)
    {
        WasAvailable |= available;
        if (IsAvailable == available) return;
        IsAvailable = available;
        OnPropertyChanged(nameof(DisplayName));
    }
    public bool Included
    {
        get => _included;
        set
        {
            if (SetProperty(ref _included, value)) changed();
        }
    }
}
