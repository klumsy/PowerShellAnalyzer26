using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class RunspaceTabViewModel
{
    internal const int OutputHistoryCapacity = 16;
    private readonly List<RecordedPipelineOutput> _outputHistory = [];
    private long _nextOutputHistoryNumber;

    public bool HasOutputHistory => _outputHistory.Count > 0;
    internal bool HasFinishedResults { get; set; }
    internal bool ResultsOutputIncomplete { get; set; }
    internal object OutputHistoryLifetime { get; private set; } = new();

    internal RecordedPipelineOutput[] CaptureOutputHistory() => [.. _outputHistory];

    internal void RecordOutputHistory(ExecutionCompletedEvent completed)
    {
        var summary = completed.Summary;
        if (summary.CapturedOutput is not { Objects.Count: > 0 } capture) return;

        var source = summary.CommandText.AsSpan().TrimStart();
        var lineEnd = source.IndexOfAny('\r', '\n');
        var firstLine = (lineEnd < 0 ? source : source[..lineEnd]).TrimEnd();
        var end = Math.Min(firstLine.Length, 140);
        if (end > 0 && end < firstLine.Length && char.IsHighSurrogate(firstLine[end - 1])) end--;
        var caption = end == 0 ? "PowerShell pipeline" : firstLine[..end].ToString();
        if (end < firstLine.Length || lineEnd >= 0) caption += "...";
        var hadHistory = HasOutputHistory;
        _outputHistory.Insert(0, new(++_nextOutputHistoryNumber, completed.Timestamp, caption,
            summary.WasStopped, summary.Errors.Count, capture));
        if (_outputHistory.Count > OutputHistoryCapacity) _outputHistory.RemoveAt(OutputHistoryCapacity);
        if (!hadHistory) OnPropertyChanged(nameof(HasOutputHistory));
    }

    internal void ClearOutputHistory()
    {
        _outputHistory.Clear();
        OutputHistoryLifetime = new();
        OnPropertyChanged(nameof(HasOutputHistory));
    }
}

public sealed record RecordedPipelineOutput(long Number, DateTimeOffset Timestamp, string Caption,
    bool WasStopped, int ErrorCount, PipelineOutputCapture Capture)
{
    public string TimeLabel => Timestamp.ToLocalTime().ToString("HH:mm:ss");
    public string CountLabel => Capture.TotalOutputs == 1 ? "1 object" : $"{Capture.TotalOutputs:N0} objects";
    public string StatusLabel => WasStopped ? "Stopped (partial run)" : ErrorCount switch
    {
        0 => "Completed", 1 => "Completed with 1 error", _ => $"Completed with {ErrorCount:N0} errors"
    };
    public string CaptureLabel => Capture.Objects.Count == Capture.TotalOutputs ? CountLabel :
        $"First {Capture.Objects.Count:N0} of {Capture.TotalOutputs:N0} objects";
}
