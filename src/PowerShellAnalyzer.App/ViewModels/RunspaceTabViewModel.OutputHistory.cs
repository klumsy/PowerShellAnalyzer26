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
    internal long? ResultsConsoleExecutionId { get; set; }
    internal object OutputHistoryLifetime { get; private set; } = new();

    internal RecordedPipelineOutput[] CaptureOutputHistory() => [.. _outputHistory];

    internal ConsoleTranscriptBlockViewModel? FindConsoleCommand(long? executionId) => executionId is { } id
        ? TranscriptBlocks.LastOrDefault(block => block.ConsoleExecutionId == id && block.HasCommandText) : null;

    internal RecordedPipelineOutput? FindRecordedOutput(ConsoleTranscriptBlockViewModel block) =>
        block.ConsoleExecutionId is { } id && ReferenceEquals(FindConsoleCommand(id), block)
            ? _outputHistory.Find(run => run.ConsoleExecutionId == id) : null;

    internal bool CanRevealOutputCommand(RecordedPipelineOutput run) =>
        _outputHistory.Exists(item => ReferenceEquals(item, run)) && FindConsoleCommand(run.ConsoleExecutionId) is not null;

    internal void RecordOutputHistory(ExecutionCompletedEvent completed, long deliveryId)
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
        var command = FindConsoleCommand(deliveryId);
        _outputHistory.Insert(0, new(++_nextOutputHistoryNumber, completed.Timestamp, caption,
            summary.WasStopped, summary.Errors.Count, capture) { ConsoleExecutionId = command?.ConsoleExecutionId });
        if (command is not null) command.HasCapturedOutput = true;
        if (_outputHistory.Count > OutputHistoryCapacity)
        {
            ClearCommandLink(_outputHistory[^1]);
            _outputHistory.RemoveAt(OutputHistoryCapacity);
        }
        if (!hadHistory) OnPropertyChanged(nameof(HasOutputHistory));
    }

    internal void ClearOutputHistory()
    {
        foreach (var run in _outputHistory) ClearCommandLink(run);
        _outputHistory.Clear();
        OutputHistoryLifetime = new();
        OnPropertyChanged(nameof(HasOutputHistory));
    }

    private void ClearCommandLink(RecordedPipelineOutput run)
    {
        if (FindConsoleCommand(run.ConsoleExecutionId) is { } block) block.HasCapturedOutput = false;
    }
}

public sealed record RecordedPipelineOutput(long Number, DateTimeOffset Timestamp, string Caption,
    bool WasStopped, int ErrorCount, PipelineOutputCapture Capture)
{
    internal long? ConsoleExecutionId { get; init; }
    public string TimeLabel => Timestamp.ToLocalTime().ToString("HH:mm:ss");
    public string CountLabel => Capture.TotalOutputs == 1 ? "1 object" : $"{Capture.TotalOutputs:N0} objects";
    public string StatusLabel => WasStopped ? "Stopped (partial run)" : ErrorCount switch
    {
        0 => "Completed", 1 => "Completed with 1 error", _ => $"Completed with {ErrorCount:N0} errors"
    };
    public string CaptureLabel => Capture.Objects.Count == Capture.TotalOutputs ? CountLabel :
        $"First {Capture.Objects.Count:N0} of {Capture.TotalOutputs:N0} objects";
}
