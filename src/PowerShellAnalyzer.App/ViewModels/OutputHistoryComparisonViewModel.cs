using System.Collections.Immutable;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Application.Services;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed class OutputHistoryComparisonViewModel : ViewModelBase, IDisposable
{
    private static readonly MatchChoice Position = new("Output position", null);
    private static readonly RowChoice AnyState = new("Any state", null);
    private RunChoice? _baseline;
    private RunChoice? _current;
    private MatchChoice _match = Position;
    private IReadOnlyList<MatchChoice> _choices = [Position];
    private CancellationTokenSource? _pending;
    private bool _applying;
    private bool _disposed;
    private bool _showSame;
    private RowChoice _rowFilter = AnyState;
    private bool _hasComparison;
    private IReadOnlyList<CapturedOutputComparison.ComparedOutputRow> _result = [];
    private IReadOnlyList<CapturedOutputComparison.ComparedOutputRow> _rows = [];
    private CapturedOutputComparison.ComparedOutputRow? _selectedRow;
    private string _summary = "";
    private string _coverage = "";
    private readonly bool _savedSnapshots;
    private readonly bool _includesLiveCapture;
    private readonly string? _runspaceName;

    internal OutputHistoryComparisonViewModel(string runspaceName, IReadOnlyList<RecordedPipelineOutput> runs, RecordedPipelineOutput? selected)
    {
        _runspaceName = runspaceName;
        Runs = runs.Select(run => new RunChoice(run)).ToArray();
        _current = Runs.FirstOrDefault(choice => ReferenceEquals(choice.Run, selected)) ?? Runs.FirstOrDefault();
        _baseline = Runs.FirstOrDefault(choice => choice.Run?.Number < _current?.Run?.Number) ??
            Runs.FirstOrDefault(choice => !ReferenceEquals(choice, _current));
    }

    internal OutputHistoryComparisonViewModel(string baselineFile, ResultSnapshot baseline, string currentFile, ResultSnapshot current)
        : this(new RunChoice(baselineFile, baseline), new RunChoice(currentFile, current), includesLiveCapture: false) { }

    internal OutputHistoryComparisonViewModel(string baselineFile, ResultSnapshot baseline, LiveResultsComparisonCapture current)
        : this(new RunChoice(baselineFile, baseline), new RunChoice(current), includesLiveCapture: true) { }

    private OutputHistoryComparisonViewModel(RunChoice baseline, RunChoice current, bool includesLiveCapture)
    {
        _savedSnapshots = true;
        _includesLiveCapture = includesLiveCapture;
        _baseline = baseline;
        _current = current;
        Runs = [_baseline, _current];
    }

    public string Title => _includesLiveCapture ? "Compare Results with Saved Baseline" :
        _savedSnapshots ? "Compare Results Snapshots" : "Compare Pipeline Runs";
    public string BaselinePickerName => _savedSnapshots ? "Baseline results capture" : "Baseline recorded run";
    public string CurrentPickerName => _savedSnapshots ? "Current results capture" : "Current recorded run";
    private string ChooseMessage => _savedSnapshots ? "Choose two different snapshots." : "Choose two different runs.";
    public IReadOnlyList<RunChoice> Runs { get; }
    public IReadOnlyList<MatchChoice> MatchChoices => _choices;
    public IReadOnlyList<RowChoice> RowChoices { get; } =
    [AnyState, new("Changed", CapturedOutputComparison.Status.Changed), new("Added", CapturedOutputComparison.Status.Added),
        new("Removed", CapturedOutputComparison.Status.Removed), new("Unavailable", CapturedOutputComparison.Status.Unavailable)];
    public IReadOnlyList<CapturedOutputComparison.ComparedOutputRow> Rows => _rows;
    public string Summary => _summary;
    public string Coverage => _coverage;
    public string EmptyMessage => _pending is not null ? "Comparing captured output..." :
        _result.Count > 0 && RowFilter.Difference is not null ? "No captured rows in this state." :
        _result.Count > 0 ? "No rows differ in the captured fields. Turn on Show Same to inspect them." :
        _hasComparison || _savedSnapshots ? "No captured rows to display." : ChooseMessage;
    public bool HasNoRows => Rows.Count == 0;
    public bool CanSearch => _hasComparison && _pending is null;
    internal bool IncludeSameFields => !_savedSnapshots || ShowSame;
    public string RowFilterSummary => RowFilter.Difference is null ? "" : $"{Rows.Count:N0} of {_result.Count:N0} rows";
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

    public RowChoice RowFilter
    {
        get => _rowFilter;
        set { if (value is not null && RowChoices.Contains(value) && SetProperty(ref _rowFilter, value)) Filter(); }
    }

    public CapturedOutputComparison.ComparedOutputRow? SelectedRow
    {
        get => _selectedRow;
        set
        {
            if (!_applying && (value is null || Rows.Any(row => ReferenceEquals(row, value))) && SetProperty(ref _selectedRow, value))
            {
                OnPropertyChanged(nameof(RowDetails));
                OnPropertyChanged(nameof(SelectedFields));
                OnPropertyChanged(nameof(CanInspectBaseline));
                OnPropertyChanged(nameof(CanInspectCurrent));
            }
        }
    }

    public string RowDetails => SelectedRow is { } row ? $"{row.Identity}  /  {row.Detail}" : "Select a row to inspect its captured fields.";
    public bool CanInspectBaseline => SelectedRow?.BeforeNumber is not null;
    public bool CanInspectCurrent => SelectedRow?.AfterNumber is not null;
    public IReadOnlyList<CapturedOutputComparison.ComparedOutputField> SelectedFields =>
        SelectedRow is not { } row ? [] : !IncludeSameFields
            ? row.Fields.Where(entry => entry.Difference != CapturedOutputComparison.Status.SameCaptured).ToArray()
            : row.Fields;

    internal RowInspection? GetRowInspection(bool baseline)
    {
        if (GetSide(baseline) is not { } side) return null;
        var (source, number, label) = side;
        if (source.Snapshot is { } snapshot && number <= snapshot.Roots.Count)
            return new SnapshotInspection(label, snapshot, [number - 1]);
        if (source.Run is { } run && run.Capture.Objects.FirstOrDefault(value => value.Number == number) is { } output)
            return new HistoryRowInspection(label, new OutputHistoryViewModel(_runspaceName!, [run]) { SelectedObject = output }, output);
        return null;
    }

    internal SnapshotInspection? GetSnapshotFieldInspection(bool baseline, CapturedOutputComparison.ComparedOutputField field)
    {
        var indexes = baseline ? field.BeforeIndexes : field.AfterIndexes;
        if (indexes.IsDefault || GetSide(baseline) is not { } side || side.Source.Snapshot is not { } snapshot ||
            side.Number > snapshot.Roots.Count || !SelectedFields.Any(candidate => ReferenceEquals(candidate, field))) return null;
        return new(side.Label, snapshot, indexes.Insert(0, side.Number - 1));
    }

    private (RunChoice Source, int Number, string Label)? GetSide(bool baseline)
    {
        if (_disposed || _pending is not null || SelectedRow is not { } row) return null;
        var source = baseline ? Baseline : Current;
        var number = baseline ? row.BeforeNumber : row.AfterNumber;
        if (source is null || number is not > 0) return null;
        return (source, number.Value, $"{(baseline ? "Baseline" : "Current")} #{number}  /  {source.Label}");
    }

    internal abstract record RowInspection(string Label);
    internal sealed record SnapshotInspection(string Label, ResultSnapshot Snapshot, ImmutableArray<int> Path) : RowInspection(Label);
    internal sealed record HistoryRowInspection(string Label, OutputHistoryViewModel History, CapturedPipelineObject Output) : RowInspection(Label);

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
        _summary = ChooseMessage;
        _coverage = "";
        _result = [];
        _hasComparison = false;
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
            var result = await Task.Run(() =>
            {
                token.ThrowIfCancellationRequested();
                if (baseline.Snapshot is { } old && current.Snapshot is { } next)
                {
                    var (options, choice) = Choose(SavedResultsComparison.MatchKeys(old, next));
                    var coverage = old.OutputIncomplete || next.OutputIncomplete
                        ? "Incomplete pipeline. Unobserved rows do not prove addition or removal. Only captured values are compared."
                        : old.HasOmissions || next.HasOmissions
                            ? "Partial snapshot: clipped and unavailable values are not compared. Missing nested data does not prove addition or removal."
                            : "Captured data only. Records match by property name; dictionary keys use stored type and spelling; sequences use position.";
                    return (choices: options, match: choice, rows: SavedResultsComparison.Compare(old, next, choice.PropertyName, token), coverage);
                }

                var left = Side(baseline.Run!);
                var right = Side(current.Run!);
                var (choices, match) = Choose(CapturedOutputComparison.MatchKeys(left, right));
                return (choices, match, rows: CapturedOutputComparison.Compare(left, right, match.PropertyName, token),
                    coverage: left.HasAllRows && right.HasAllRows ? "Stored scalar fields only. Nested, deferred and redacted values aren't compared."
                        : "Partial capture: matching uses recorded rows. Absence on a partial side isn't proven.");

                (MatchChoice[] Choices, MatchChoice Selection) Choose(IEnumerable<string> keys)
                {
                    var choices = keys.Select(name => new MatchChoice(name, name)).Prepend(Position).ToArray();
                    return (choices, choices.FirstOrDefault(item => string.Equals(item.PropertyName, selectedKey, StringComparison.OrdinalIgnoreCase))
                        ?? Position);
                }
            }, token);
            if (_disposed || !ReferenceEquals(_pending, request)) return;
            SetChoices(result.choices, result.match);
            _result = result.rows;
            _hasComparison = true;
            _summary = $"{Count(CapturedOutputComparison.Status.Added)} added  /  {Count(CapturedOutputComparison.Status.Removed)} removed" +
                $"  /  {Count(CapturedOutputComparison.Status.Changed)} changed  /  {Count(CapturedOutputComparison.Status.Unavailable)} unavailable";
            _coverage = result.coverage;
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
        _rows = RowFilter.Difference is { } state ? _result.Where(row => row.Difference == state).ToArray() :
            ShowSame ? _result : _result.Where(row => row.Difference != CapturedOutputComparison.Status.SameCaptured).ToArray();
        _selectedRow = _selectedRow is { } selected && Rows.Any(row => ReferenceEquals(row, selected)) ? selected : Rows.FirstOrDefault();
        _applying = true;
        try
        {
            OnPropertyChanged(nameof(Rows));
            OnPropertyChanged(nameof(SelectedRow));
            OnPropertyChanged(nameof(RowDetails));
            OnPropertyChanged(nameof(SelectedFields));
            OnPropertyChanged(nameof(CanInspectBaseline));
            OnPropertyChanged(nameof(CanInspectCurrent));
            OnPropertyChanged(nameof(Summary));
            OnPropertyChanged(nameof(Coverage));
            OnPropertyChanged(nameof(EmptyMessage));
            OnPropertyChanged(nameof(HasNoRows));
            OnPropertyChanged(nameof(CanChooseMatch));
            OnPropertyChanged(nameof(CanSearch));
            OnPropertyChanged(nameof(RowFilterSummary));
        }
        finally { _applying = false; }
    }

    private static CapturedOutputComparison.Side Side(RecordedPipelineOutput run) => new(run.Capture, !run.WasStopped && run.ErrorCount == 0);

    public sealed record RowChoice(string Label, CapturedOutputComparison.Status? Difference);

    public void Dispose()
    {
        _disposed = true;
        var pending = _pending;
        _pending = null;
        pending?.Cancel();
    }

    public sealed class RunChoice
    {
        internal RunChoice(RecordedPipelineOutput run)
        {
            Run = run;
            Label = $"Run #{run.Number}  /  {run.CaptureLabel}";
            Description = $"{run.TimeLabel}  /  {run.StatusLabel}: {run.Caption}";
        }

        internal RunChoice(string path, ResultSnapshot snapshot)
        {
            Snapshot = snapshot;
            Label = Path.GetFileName(path);
            Description = $"{path}\n{snapshot.Roots.Count:N0} of {snapshot.OutputCount:N0} saved rows  /  {snapshot.CapturedAt.ToLocalTime():g}";
        }

        internal RunChoice(LiveResultsComparisonCapture capture)
        {
            Snapshot = capture.Snapshot;
            Label = $"Captured: {capture.RunspaceName}";
            Description = $"{Snapshot.Roots.Count:N0} of {Snapshot.OutputCount:N0} rows captured from {capture.RunspaceName}  /  {Snapshot.CapturedAt.ToLocalTime():g}";
        }

        public RecordedPipelineOutput? Run { get; }
        internal ResultSnapshot? Snapshot { get; }
        public string Label { get; }
        public string Description { get; }
    }

    public sealed record MatchChoice(string Label, string? PropertyName);
}
