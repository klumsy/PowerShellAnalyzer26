using PowerShellAnalyzer.Application.Services;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed class OutputHistoryComparisonViewModel : ViewModelBase, IDisposable
{
    private static readonly MatchChoice Position = new("Output position", null);
    private RunChoice? _baseline;
    private RunChoice? _current;
    private MatchChoice _match = Position;
    private IReadOnlyList<MatchChoice> _choices = [Position];
    private CancellationTokenSource? _pending;
    private bool _applying;
    private bool _disposed;
    private bool _showSame;
    private IReadOnlyList<CapturedOutputComparison.ComparedOutputRow> _result = [];
    private IReadOnlyList<CapturedOutputComparison.ComparedOutputRow> _rows = [];
    private CapturedOutputComparison.ComparedOutputRow? _selectedRow;
    private string _summary = "";
    private string _coverage = "";

    internal OutputHistoryComparisonViewModel(IReadOnlyList<RecordedPipelineOutput> runs, RecordedPipelineOutput? selected)
    {
        Runs = runs.Select(run => new RunChoice(run)).ToArray();
        _current = Runs.FirstOrDefault(choice => ReferenceEquals(choice.Run, selected)) ?? Runs.FirstOrDefault();
        _baseline = Runs.FirstOrDefault(choice => choice.Run.Number < _current?.Run.Number) ??
            Runs.FirstOrDefault(choice => !ReferenceEquals(choice, _current));
    }

    public IReadOnlyList<RunChoice> Runs { get; }
    public IReadOnlyList<MatchChoice> MatchChoices => _choices;
    public IReadOnlyList<CapturedOutputComparison.ComparedOutputRow> Rows => _rows;
    public string Summary => _summary;
    public string Coverage => _coverage;
    public string EmptyMessage => _pending is not null ? "Comparing captured output..." :
        _result.Count > 0 ? "No rows differ in the captured fields. Turn on Show Same to inspect them." : "Choose two different runs.";
    public bool HasNoRows => Rows.Count == 0;
    public bool CanChooseMatch => _pending is null && MatchChoices.Count > 1;
    public bool CanSwap => _baseline is not null && _current is not null && !ReferenceEquals(_baseline, _current);

    public RunChoice? Baseline
    {
        get => _baseline;
        set { if (!_applying && (value is null || Runs.Contains(value)) && SetProperty(ref _baseline, value)) Refresh(); }
    }

    public RunChoice? Current
    {
        get => _current;
        set { if (!_applying && (value is null || Runs.Contains(value)) && SetProperty(ref _current, value)) Refresh(); }
    }

    public MatchChoice Match
    {
        get => _match;
        set { if (!_applying && value is not null && MatchChoices.Contains(value) && SetProperty(ref _match, value)) Refresh(); }
    }

    public bool ShowSame
    {
        get => _showSame;
        set { if (SetProperty(ref _showSame, value)) Filter(); }
    }

    public CapturedOutputComparison.ComparedOutputRow? SelectedRow
    {
        get => _selectedRow;
        set
        {
            if (!_applying && (value is null || Rows.Contains(value)) && SetProperty(ref _selectedRow, value))
                OnPropertyChanged(nameof(RowDetails));
        }
    }

    public string RowDetails => SelectedRow is { } row ? $"{row.Identity}  /  {row.Detail}" : "Select a row to inspect its captured fields.";

    internal void Swap()
    {
        if (!CanSwap) return;
        (_baseline, _current) = (_current, _baseline);
        _applying = true;
        try
        {
            OnPropertyChanged(nameof(Baseline));
            OnPropertyChanged(nameof(Current));
        }
        finally { _applying = false; }
        Refresh();
    }

    internal async void Refresh()
    {
        if (_disposed) return;
        _pending?.Cancel();
        _pending = null;
        _summary = "Choose two different runs.";
        _coverage = "";
        _result = [];
        OnPropertyChanged(nameof(CanSwap));
        if (Baseline is not { } baseline || Current is not { } current || ReferenceEquals(baseline, current))
        {
            SetChoices([Position], Position);
            Filter();
            return;
        }

        using var request = new CancellationTokenSource();
        _pending = request;
        var token = request.Token;
        var selectedKey = Match.PropertyName;
        _summary = "Comparing captured output...";
        Filter();
        try
        {
            var left = Side(baseline.Run);
            var right = Side(current.Run);
            var result = await Task.Run(() =>
            {
                token.ThrowIfCancellationRequested();
                var choices = CapturedOutputComparison.MatchKeys(left, right).Select(name => new MatchChoice(name, name))
                    .Prepend(Position).ToArray();
                var match = choices.FirstOrDefault(item => string.Equals(item.PropertyName, selectedKey, StringComparison.OrdinalIgnoreCase))
                    ?? Position;
                return (choices, match, rows: CapturedOutputComparison.Compare(left, right, match.PropertyName, token));
            }, token);
            if (_disposed || !ReferenceEquals(_pending, request)) return;
            SetChoices(result.choices, result.match);
            _result = result.rows;
            _summary = $"{Count(CapturedOutputComparison.Status.Added)} added  /  {Count(CapturedOutputComparison.Status.Removed)} removed" +
                $"  /  {Count(CapturedOutputComparison.Status.Changed)} changed  /  {Count(CapturedOutputComparison.Status.Unavailable)} unavailable";
            _coverage = left.HasAllRows && right.HasAllRows ? "Stored scalar fields only. Nested, deferred and redacted values aren't compared."
                : "Partial capture: matching uses recorded rows. Absence on a partial side isn't proven.";
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException)
        {
            if (!_disposed && ReferenceEquals(_pending, request))
                _summary = "Could not compare the captured rows.";
        }
        finally
        {
            if (ReferenceEquals(_pending, request))
            {
                _pending = null;
                Filter();
            }
        }
    }

    private void SetChoices(IReadOnlyList<MatchChoice> choices, MatchChoice selection)
    {
        _applying = true;
        try
        {
            _choices = choices;
            _match = selection;
            OnPropertyChanged(nameof(MatchChoices));
            OnPropertyChanged(nameof(Match));
        }
        finally { _applying = false; }
    }

    private int Count(CapturedOutputComparison.Status status) => _result.Count(row => row.Difference == status);

    private void Filter()
    {
        _rows = ShowSame ? _result : _result.Where(row => row.Difference != CapturedOutputComparison.Status.SameCaptured).ToArray();
        _selectedRow = _selectedRow is { } selected && Rows.Contains(selected) ? selected : Rows.FirstOrDefault();
        _applying = true;
        try
        {
            OnPropertyChanged(nameof(Rows));
            OnPropertyChanged(nameof(SelectedRow));
            OnPropertyChanged(nameof(RowDetails));
            OnPropertyChanged(nameof(Summary));
            OnPropertyChanged(nameof(Coverage));
            OnPropertyChanged(nameof(EmptyMessage));
            OnPropertyChanged(nameof(HasNoRows));
            OnPropertyChanged(nameof(CanChooseMatch));
        }
        finally { _applying = false; }
    }

    private static CapturedOutputComparison.Side Side(RecordedPipelineOutput run) => new(run.Capture, !run.WasStopped && run.ErrorCount == 0);

    public void Dispose()
    {
        _disposed = true;
        var pending = _pending;
        _pending = null;
        pending?.Cancel();
    }

    public sealed record RunChoice(RecordedPipelineOutput Run)
    {
        public string Label => $"Run #{Run.Number}  /  {Run.CaptureLabel}";
        public string Description => $"{Run.TimeLabel}  /  {Run.StatusLabel}: {Run.Caption}";
    }

    public sealed record MatchChoice(string Label, string? PropertyName);
}
