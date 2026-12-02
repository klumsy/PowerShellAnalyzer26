using Avalonia;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Application.Services;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed record ResultSummaryColumn(string? Key, string Name);

public sealed record ResultSummaryRow(string Caption, string Path, int Depth, CapturedResultStatistics Statistics)
{
    public Thickness Indent => new(7 + Depth * 12, 0, 5, 0);
    public string Sum => Statistics.Sum?.Display ?? string.Empty;
    public string Average => Statistics.Average?.Display ?? string.Empty;
    public string Minimum => Statistics.Minimum?.Display ?? string.Empty;
    public string Maximum => Statistics.Maximum?.Display ?? string.Empty;
}

public sealed class ResultSummaryDraft : ViewModelBase, IDisposable
{
    private static readonly ResultSummaryColumn CountOnly = new(null, "Count only");
    private readonly ResultSummaryCapture _capture;
    private readonly CancellationTokenSource _lifetime;
    private CancellationTokenSource? _request;
    private ResultSummaryColumn? _measure;
    private IReadOnlyList<ResultSummaryColumn> _measures = [];
    private IReadOnlyList<ResultSummaryRow> _rows = [];
    private bool _calculating;
    private bool _disposed;

    internal ResultSummaryDraft(ResultSummaryCapture capture)
    {
        _capture = capture;
        _lifetime = CancellationTokenSource.CreateLinkedTokenSource(capture.HistoryToken);
    }

    public string Scope => _capture.Scope;
    public string Coverage => _capture.Filter is { Length: > 0 } filter
        ? $"{_capture.RowCount:N0} matching rows  |  Filter: {filter}" : $"{_capture.RowCount:N0} captured rows";
    public IReadOnlyList<ResultSummaryColumn> Measures => _measures;
    public IReadOnlyList<ResultSummaryRow> Rows => _rows;
    public bool HasMeasure => _measure?.Key is not null;
    public bool IsCalculating => _calculating;
    public bool CanCopy => !_calculating && _rows.Count > 0;
    public string Notice => _calculating ? "Summarizing captured rows..." : HasMeasure
        ? "Parents include their subgroups. Numbers excludes missing, text, and non-finite values. \u2248 indicates rounding."
        : "Parents include their subgroups. Only captured rows are counted.";

    public ResultSummaryColumn? Measure
    {
        get => _measure;
        set
        {
            if (_disposed || value is null || !_measures.Contains(value) || !SetProperty(ref _measure, value)) return;
            OnPropertyChanged(nameof(HasMeasure));
            _ = RefreshAsync(discover: false);
        }
    }

    internal Task LoadAsync() => RefreshAsync(discover: true);

    private async Task RefreshAsync(bool discover)
    {
        if (_disposed) return;
        _request?.Cancel();
        using var request = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _request = request;
        var token = request.Token;
        var selected = _measure;
        _calculating = true;
        _rows = [];
        NotifyProjection();
        try
        {
            var projection = await Task.Run(() =>
            {
                var choices = discover ? FindMeasures(token) : null;
                var metric = choices?.Skip(1).FirstOrDefault() ?? selected ?? CountOnly;
                return (Choices: choices, Metric: metric, Rows: BuildReport(metric.Key, token));
            }, token);
            if (_disposed || request.IsCancellationRequested || !ReferenceEquals(_request, request)) return;
            if (projection.Choices is { } measures)
            {
                _measures = measures;
                OnPropertyChanged(nameof(Measures));
                _measure = projection.Metric;
                OnPropertyChanged(nameof(Measure));
                OnPropertyChanged(nameof(HasMeasure));
            }
            _rows = projection.Rows;
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested)
        {
        }
        finally
        {
            if (ReferenceEquals(_request, request))
            {
                _request = null;
                _calculating = false;
                if (!_disposed) NotifyProjection();
            }
        }
    }

    private void NotifyProjection()
    {
        OnPropertyChanged(nameof(Rows));
        OnPropertyChanged(nameof(IsCalculating));
        OnPropertyChanged(nameof(CanCopy));
        OnPropertyChanged(nameof(Notice));
    }

    private ResultSummaryColumn[] FindMeasures(CancellationToken token)
    {
        var found = new HashSet<string>(StringComparer.Ordinal);
        foreach (var group in _capture.Roots) Visit(group);
        return [CountOnly, .. _capture.Columns.Where(found.Contains).Select(column => new ResultSummaryColumn(column, ResultTableColumn.Label(column)))];

        void Visit(ResultTreeNodeViewModel node)
        {
            token.ThrowIfCancellationRequested();
            if (node.Row is { } row) found.UnionWith(row.CapturedNumericColumns);
            else foreach (var child in node.Children) Visit(child);
        }
    }

    private IReadOnlyList<ResultSummaryRow> BuildReport(string? metric, CancellationToken token)
    {
        var rows = new List<ResultSummaryRow>();
        var prefix = _capture.Ancestors.Length == 0 ? string.Empty : string.Join(" / ", _capture.Ancestors) + " / ";
        // The grouped projection never mutates its branch membership after publication.
        foreach (var root in _capture.Roots) Visit(root, prefix, 0);
        return rows;

        CapturedResultAccumulator Visit(ResultTreeNodeViewModel group, string parent, int depth)
        {
            token.ThrowIfCancellationRequested();
            var caption = Caption(group);
            var path = parent + caption;
            var accumulator = new CapturedResultAccumulator();
            var index = rows.Count;
            // Reserve the parent row so the report follows the grid's parent-first order.
            rows.Add(null!);
            foreach (var child in group.Children)
            {
                token.ThrowIfCancellationRequested();
                if (child.Row is { } row) accumulator.Add(row, metric);
                else accumulator.Merge(Visit(child, path + " / ", depth + 1));
            }
            rows[index] = new(caption, path, depth, accumulator.Summarize());
            return accumulator;
        }
    }

    internal async Task<string?> BuildCsvAsync()
    {
        if (_disposed || !CanCopy) return null;
        var rows = _rows;
        var measure = _measure;
        var token = _lifetime.Token;
        try
        {
            var csv = await Task.Run(() =>
            {
                using var writer = new StringWriter();
                ResultsCsvWriter.WriteSummary(writer, rows.Select(row => (row.Path, row.Statistics)), measure?.Key is null ? null : measure.Name, token);
                return writer.ToString();
            }, token);
            return !_disposed && CanCopy && ReferenceEquals(_rows, rows) ? csv : null;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            return null;
        }
    }

    internal static string Caption(ResultTreeNodeViewModel group) => group.GroupPath is { } path
        ? $"{ResultTableColumn.Label(path.Column)} = {group.GroupKey}" : group.GroupKey;

    public void Dispose()
    {
        _disposed = true;
        _lifetime.Cancel();
        _lifetime.Dispose();
    }
}
