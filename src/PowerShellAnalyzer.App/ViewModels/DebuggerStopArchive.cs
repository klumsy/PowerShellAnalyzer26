using System.Globalization;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed class DebuggerStopArchive
{
    internal const int StopLimit = 32;
    internal const int LocalLimit = 48;
    private const int TextLimit = 512;
    private readonly Queue<RecordedStop> _stops = new();
    private long _number;
    private long _lastStopId;

    internal int Count => _stops.Count;
    internal IReadOnlyList<RecordedStop> Capture() => _stops.Reverse().ToArray();

    internal bool Record(long stopId, string location, string reason, string? function, DateTimeOffset timestamp,
        OwnedSourceExcerpt? source, IEnumerable<RecordedLocal> locals, int localCount, bool hasVerifiedLocals)
    {
        if (stopId <= _lastStopId) return false;

        _lastStopId = stopId;
        var captured = hasVerifiedLocals ? locals.Take(LocalLimit).Select(static local => local with
        {
            Name = Bound(local.Name), Type = Bound(local.Type), Value = Bound(local.Value),
            Previous = local.Previous is { } previous ? Bound(previous) : null,
            HasCompleteName = local.Name.Length <= TextLimit,
            HasComparableValue = local.HasComparableValue && local.Type.Length <= TextLimit && local.Value.Length <= TextLimit
        }).ToArray() : [];
        if (_stops.Count == StopLimit) _stops.Dequeue();
        _stops.Enqueue(new(++_number, stopId, Bound(location), Bound(reason),
            string.IsNullOrWhiteSpace(function) ? "<script>" : Bound(function), timestamp,
            source?.AsHistorical(), Array.AsReadOnly(captured), Math.Max(0, localCount - captured.Length), hasVerifiedLocals));
        return true;
    }

    internal void Clear()
    {
        _stops.Clear();
        _number = _lastStopId = 0;
    }

    private static string Bound(string value)
    {
        if (value.Length <= TextLimit) return value;
        var end = TextLimit - 3;
        if (char.IsHighSurrogate(value[end - 1])) end--;
        return string.Concat(value.AsSpan(0, end), "...");
    }

    public sealed record RecordedStop(long Number, long StopId, string Location, string Reason, string Function,
        DateTimeOffset Timestamp, OwnedSourceExcerpt? Source, IReadOnlyList<RecordedLocal> Locals, int OmittedLocals, bool HasVerifiedLocals)
    {
        public string Label => $"Stop {Number}";
        public string TimestampLabel => Timestamp.ToLocalTime().ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture);
        public string Context => $"{Function}  /  {Reason}";
        public string LocalsNotice => !HasVerifiedLocals ? "No verified locals were captured at this stop."
            : OmittedLocals > 0 ? $"{Locals.Count} shown, {OmittedLocals} omitted"
            : Locals.Count switch
            {
                0 => "No locals at this stop",
                1 => "1 captured local",
                _ => $"{Locals.Count} captured locals"
            };
        public bool HasNoSource => Source is null;
    }

    public sealed record RecordedLocal(string Name, string Type, string Value, string? Change, string? Previous)
    {
        internal bool HasCompleteName { get; init; } = true;
        internal bool HasComparableValue { get; init; }
        public string Details => Previous is null ? $"{Type}\n{Value}" : $"{Type}\n{Value}\nPrevious: {Previous}";
    }
}
