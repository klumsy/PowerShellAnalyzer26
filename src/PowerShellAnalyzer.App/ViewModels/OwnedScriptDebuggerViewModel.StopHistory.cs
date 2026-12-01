using System.Globalization;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class OwnedScriptDebuggerViewModel
{
    internal const int StopHistoryLimit = 32;
    internal const int StopHistoryLocalLimit = 48;
    private const int HistoryTextLimit = 512;
    private readonly Queue<RecordedStop> _stopHistory = new();
    private long _recordedStopCount;
    private long _lastRecordedStopId;

    public bool CanBrowseStopHistory => !_closing && !_restartPending && !_actionPending && _stopHistory.Count > 0 &&
        PendingHostPrompt is null &&
        (CanResume || _phase == Phase.Finished);

    internal IReadOnlyList<RecordedStop> CaptureStopHistory() => _stopHistory.Reverse().ToArray();

    private void RecordStop(CapturedStop stop, string reason, DateTimeOffset timestamp)
    {
        if (stop.StopId <= _lastRecordedStopId)
        {
            return;
        }

        _lastRecordedStopId = stop.StopId;
        var active = stop.Frames.FirstOrDefault(static frame => frame.IsActive);
        var locals = active is { HasVerifiedLocalScope: true } ? stop.Locals : [];
        var recorded = locals.Take(StopHistoryLocalLimit).Select(static local => new RecordedLocal(
            Bound(local.Name), Bound(local.Type), Bound(local.Value),
            local.ChangeBadge, local.PreviousValue is { } previous ? Bound(previous) : null)).ToArray();
        if (_stopHistory.Count == StopHistoryLimit)
        {
            _stopHistory.Dequeue();
        }
        _stopHistory.Enqueue(new RecordedStop(++_recordedStopCount, stop.StopId, Bound(stop.Location), reason,
            active?.FunctionName is { Length: > 0 } name ? Bound(name) : "<script>",
            timestamp, active?.Excerpt?.AsHistorical(), Array.AsReadOnly(recorded), locals.Count - recorded.Length));
    }

    private void ResetStopHistory()
    {
        _stopHistory.Clear();
        _recordedStopCount = _lastRecordedStopId = 0;
    }

    private static string Bound(string value)
    {
        if (value.Length <= HistoryTextLimit)
        {
            return value;
        }
        var end = HistoryTextLimit - 3;
        if (char.IsHighSurrogate(value[end - 1]))
        {
            end--;
        }
        return string.Concat(value.AsSpan(0, end), "...");
    }

    public sealed record RecordedStop(long Number, long StopId, string Location, string Reason, string Function,
        DateTimeOffset Timestamp, OwnedSourceExcerpt? Source, IReadOnlyList<RecordedLocal> Locals, int OmittedLocals)
    {
        public string Label => $"Stop {Number}";
        public string TimestampLabel => Timestamp.ToLocalTime().ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture);
        public string Context => $"{Function}  /  {Reason}";
        public string LocalsNotice => OmittedLocals > 0 ? $"{Locals.Count} shown, {OmittedLocals} omitted"
            : Locals.Count switch
            {
                0 => "No verified locals were captured at this stop.",
                1 => "1 captured local",
                _ => $"{Locals.Count} captured locals"
            };
        public bool HasNoSource => Source is null;
    }

    public sealed record RecordedLocal(string Name, string Type, string Value, string? Change, string? Previous)
    {
        public string Details => Previous is null ? $"{Type}\n{Value}" : $"{Type}\n{Value}\nPrevious: {Previous}";
    }
}
