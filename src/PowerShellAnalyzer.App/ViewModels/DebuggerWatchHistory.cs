namespace PowerShellAnalyzer.App.ViewModels;

internal sealed class DebuggerWatchHistory
{
    internal const int Limit = 16;
    private const int ValueLimit = 1024;
    private readonly List<DebuggerWatchHistoryRow> _captures = [];

    internal bool HasCaptures => _captures.Count != 0;

    internal void Record(long run, long stop, int frame, string location, string source, string value,
        DebuggerStopArchive.RecordedStop? recordedStop)
    {
        if (run <= 0 || stop <= 0 || frame < 0) return;
        var point = recordedStop is { StopId: var recorded } && recorded == stop
            ? $"{recordedStop.RunLabel} / {recordedStop.Label}" : $"Stop {stop}";
        var key = (run, stop, frame);
        var existing = _captures.FindIndex(row => row.Key == key);
        if (existing >= 0) _captures.RemoveAt(existing);
        else if (_captures.Count == Limit) _captures.RemoveAt(_captures.Count - 1);

        _captures.Insert(0, new(point, Bound(location, 256), source, Bound(value, ValueLimit), value.Length > ValueLimit) { Key = key });
    }

    internal DebuggerWatchHistorySnapshot? Capture(string expression) => HasCaptures
        ? new(Bound(expression, 512), Array.AsReadOnly(_captures.ToArray())) : null;

    internal void Clear() => _captures.Clear();

    private static string Bound(string text, int capacity)
    {
        if (text.Length <= capacity) return text;
        var end = capacity - 3;
        if (char.IsHighSurrogate(text[end - 1])) end--;
        return string.Concat(text.AsSpan(0, end), "...");
    }
}

internal sealed record DebuggerWatchHistorySnapshot(string Expression, IReadOnlyList<DebuggerWatchHistoryRow> Rows);

public sealed record DebuggerWatchHistoryRow(string Point, string Frame, string Source, string Value, bool IsClipped)
{
    internal (long Run, long Stop, int Frame) Key { get; init; }
    public string ValuePreview => Value.Length == 0 ? "(empty string)" : Value.Replace('\r', ' ').Replace('\n', ' ');
    public string DetailLabel => $"{Point}  |  {Frame}  |  {Source}" + (IsClipped ? "  |  Clipped" : "");
}
