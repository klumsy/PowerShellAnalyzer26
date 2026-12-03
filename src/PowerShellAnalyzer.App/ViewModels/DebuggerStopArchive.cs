using System.Globalization;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed class DebuggerStopArchive
{
    internal const int StopLimit = 32;
    internal const int LocalLimit = 48;
    internal const int FrameLimit = 12;
    internal const int CallerLocalLimit = 24;
    internal const int BreakpointHitLimit = 16;
    internal const int MemberLimitPerStop = 384;
    internal const int MemberLimitPerLocal = 48;
    private const int MemberDepthLimit = 4;
    private const int TextLimit = 512;
    private readonly Queue<RecordedStop> _stops = new();
    private long _number;
    private long _lastStopId;
    private long _lastRunId;
    private long _runNumber;

    internal int Count => _stops.Count;
    internal bool LatestHasBreakpointHits(long runId, long stopId) => CaptureLatest(runId, stopId)?.BreakpointHits.Count > 0;
    internal RecordedStop? CaptureLatest(long runId, long stopId) => runId == _lastRunId &&
        _stops.LastOrDefault() is { } latest && latest.StopId == stopId ? latest : null;
    internal IReadOnlyList<RecordedStop> Capture() => _stops.Reverse().ToArray();

    internal bool Record(StopCapture capture, string reason, DateTimeOffset timestamp, long runId)
    {
        if (capture.StopId <= 0 || runId <= 0 || runId < _lastRunId ||
            runId == _lastRunId && capture.StopId <= _lastStopId) return false;

        if (runId != _lastRunId)
        {
            _lastRunId = runId;
            _runNumber++;
        }

        _lastStopId = capture.StopId;
        if (_stops.Count == StopLimit) _stops.Dequeue();
        _stops.Enqueue(new(++_number, capture.StopId, Bound(reason), timestamp, capture.Execution, capture.Frames, capture.OmittedFrames)
        {
            BreakpointHits = capture.BreakpointHits,
            OmittedBreakpointHits = capture.OmittedBreakpointHits,
            RunNumber = _runNumber
        });
        return true;
    }

    internal static StopCapture Project(DebugStopInfo stop)
    {
        var candidates = stop.CallStack.Where(static frame => !frame.IsHostInfrastructure).GroupBy(static frame => frame.Index).ToArray();
        var activeGroup = candidates.FirstOrDefault(group => group.Key == stop.ActiveFrameIndex);
        var active = activeGroup?.Take(2).ToArray();
        var execution = active is [var frame] ? frame : null;
        var verifiedStop = !stop.IsAttachedRunspace && execution is { HasVerifiedLocalScope: true } &&
            (string.IsNullOrEmpty(stop.ScriptPath) || execution.Line == stop.Line && string.Equals(execution.ScriptPath, stop.ScriptPath,
                OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal));
        var location = DebuggerSourceLocation.FromStop(stop)?.DisplayText ?? "Source unavailable";
        var executionText = verifiedStop ? execution?.DataTips?.SourceText : null;
        Dictionary<string, string?>? fingerprints = null;
        var memberBudget = MemberLimitPerStop;
        var executionExcerpt = OwnedSourceExcerpt.FromCapture(executionText, stop.Line, false, stop.Column);
        var primary = ProjectFrame(stop.ActiveFrameIndex, true, execution?.FunctionName ?? stop.FunctionName, location,
            executionExcerpt, stop.Locals.Select(ProjectLocal), stop.Locals.Count, verifiedStop) with
        { JumpTarget = CaptureSourceTarget(stop.ScriptPath, executionText, executionExcerpt) };
        var frames = new List<RecordedFrame>(FrameLimit) { primary };
        var omitted = active is { Length: > 1 } ? activeGroup!.Count() : 0;
        foreach (var group in candidates.Where(group => group.Key != stop.ActiveFrameIndex))
        {
            if (frames.Count == FrameLimit || group.Skip(1).Any())
            {
                omitted += group.Count();
                continue;
            }

            var caller = group.First();
            var verified = verifiedStop && caller.HasVerifiedLocalScope;
            var text = verified ? caller.DataTips?.SourceText : null;
            var excerpt = OwnedSourceExcerpt.FromCapture(text, caller.Line, false, caller.Column);
            frames.Add(ProjectFrame(caller.Index, false, caller.FunctionName,
                DebuggerSourceLocation.FromFrame(caller)?.DisplayText ?? "Source unavailable",
                excerpt, caller.Locals.Select(ProjectLocal), caller.Locals.Count, verified) with
            { JumpTarget = CaptureSourceTarget(caller.ScriptPath, text, excerpt) });
        }
        var hits = stop.Breakpoints.Take(BreakpointHitLimit).Select(ProjectBreakpointHit).ToArray();
        return new(stop.StopId, primary, frames.AsReadOnly(), omitted)
        {
            BreakpointHits = Array.AsReadOnly(hits),
            OmittedBreakpointHits = stop.Breakpoints.Count - hits.Length
        };

        RecordedSourceTarget? CaptureSourceTarget(string? path, string? text, OwnedSourceExcerpt? excerpt)
        {
            if (excerpt is not { MarkedColumn: { } column } || path is not { Length: > 0 and <= 4096 } ||
                !Path.IsPathFullyQualified(path) || text is null) return null;

            // Frames in the same script share the runtime's source string.
            fingerprints ??= new(ReferenceEqualityComparer.Instance);
            if (!fingerprints.TryGetValue(text, out var fingerprint))
                fingerprints[text] = fingerprint = RuntimeErrorSource.Fingerprint(text);
            return fingerprint is not null ? new(path, excerpt.MarkedLine, column, fingerprint) : null;
        }

        RecordedLocal ProjectLocal(DebugVariableInfo local) =>
            new(local.Name, local.TypeName, local.CapturedStructure?.Summary ?? local.DisplayValue,
                local.Change is { } change ? change.IsNew ? "New" : "Changed" : null, local.Change?.PreviousDisplayValue)
            {
                HasComparableValue = !local.IsTypeOnly && !local.IsSummary && local.CapturedStructure is null,
                Structure = CaptureMembers(local.CapturedStructure, ref memberBudget)
            };
    }

    private static RecordedBreakpointHit ProjectBreakpointHit(BreakpointInfo point)
    {
        var kind = point.Kind switch
        {
            BreakpointKind.Command => "Command",
            BreakpointKind.Variable => "Variable",
            _ => point.Column > 0 ? "Statement" : "Line"
        };
        var location = string.IsNullOrEmpty(point.Path) ? null : Bound(FormatLocation(point.Path, point.Line, point.Column));
        var target = Bound((point.Kind is BreakpointKind.Line ? location : point.Target) ?? "Target unavailable");
        var label = point.Kind is BreakpointKind.Line && !string.IsNullOrEmpty(point.Path)
            ? FormatLocation(point.Path[(point.Path.LastIndexOfAny(['/', '\\']) + 1)..], point.Line, point.Column) : target;
        var rule = point.HitFilter switch
        {
            { Mode: BreakpointHitMode.Exactly } filter => $"Exactly {filter.Count}",
            { Mode: BreakpointHitMode.AtLeast } filter => $"At least {filter.Count}",
            { Mode: BreakpointHitMode.Multiple } filter => $"Every {filter.Count}",
            _ => null
        };
        return new(point.Id, kind, target, Bound(label), point.HitCount, location,
            point.Access?.ToString(), rule, point.Condition is { Length: > 0 } condition ? Bound(condition) : null,
            point.HasCustomAction);
    }

    private static string FormatLocation(string path, int line, int column) => line <= 0 ? path
        : column > 0 ? $"{path}:{line}:{column}" : $"{path}:{line}";

    private static DebugCapturedLocalStructure? CaptureMembers(DebugCapturedLocalStructure? source, ref int stopBudget)
    {
        if (source is null || stopBudget == 0) return null;
        var localBudget = Math.Min(stopBudget, MemberLimitPerLocal);
        var remaining = localBudget;
        var complete = source.IsShapeComplete;
        var members = Copy(source.Members, 1);
        stopBudget -= localBudget - remaining;
        return new(Bound(source.Summary), members) { IsShapeComplete = complete, Shape = source.Shape };

        IReadOnlyList<DebugCapturedLocalMember> Copy(IReadOnlyList<DebugCapturedLocalMember> items, int depth)
        {
            if (items.Count == 0) return [];
            if (depth > MemberDepthLimit || remaining == 0)
            {
                complete = false;
                return [];
            }
            var copy = new List<DebugCapturedLocalMember>(Math.Min(items.Count, remaining));
            foreach (var item in items)
            {
                if (remaining == 0)
                {
                    complete = false;
                    break;
                }
                remaining--;
                var children = Copy(item.Children, depth + 1);
                // History owns bounded data only, never watch expressions or live values.
                copy.Add(new(Bound(item.Name), Bound(item.Value), item.TypeName is { } type ? Bound(type) : null,
                    children)
                {
                    ComparisonName = item.ComparisonName is { Length: <= TextLimit } name ? name : null,
                    ComparisonValue = item.ComparisonValue is { } scalar && scalar.Text.Length <= TextLimit &&
                        scalar.TypeName.Length <= TextLimit ? scalar : null,
                    ChildShape = item.ChildShape,
                    IsChildShapeComplete = item.IsChildShapeComplete && children.Count == item.Children.Count
                });
            }
            return copy.AsReadOnly();
        }
    }

    internal static RecordedFrame ProjectFrame(int index, bool isExecution, string? function, string location,
        OwnedSourceExcerpt? source, IEnumerable<RecordedLocal> locals, int localCount, bool verified)
    {
        var captured = verified ? locals.Take(isExecution ? LocalLimit : CallerLocalLimit).Select(static local => local with
        {
            Name = Bound(local.Name), Type = Bound(local.Type), Value = Bound(local.Value),
            Previous = local.Previous is { } previous ? Bound(previous) : null,
            HasCompleteName = local.HasCompleteName && local.Name.Length <= TextLimit,
            HasComparableValue = local.HasComparableValue && local.Type.Length <= TextLimit && local.Value.Length <= TextLimit
        }).ToArray() : [];
        return new(index, isExecution, string.IsNullOrWhiteSpace(function) ? "<script>" : Bound(function), Bound(location),
            verified ? source?.AsHistorical() : null, Array.AsReadOnly(captured), verified ? Math.Max(0, localCount - captured.Length) : 0,
            verified);
    }

    internal void Clear()
    {
        _stops.Clear();
        _number = _lastStopId = _lastRunId = _runNumber = 0;
    }

    private static string Bound(string value)
    {
        if (value.Length <= TextLimit) return value;
        var end = TextLimit - 3;
        if (char.IsHighSurrogate(value[end - 1])) end--;
        return string.Concat(value.AsSpan(0, end), "...");
    }

    internal sealed record StopCapture(long StopId, RecordedFrame Execution, IReadOnlyList<RecordedFrame> Frames, int OmittedFrames)
    {
        internal IReadOnlyList<RecordedBreakpointHit> BreakpointHits { get; init; } = [];
        internal int OmittedBreakpointHits { get; init; }
    }

    public sealed record RecordedStop(long Number, long StopId, string Reason, DateTimeOffset Timestamp,
        RecordedFrame ExecutionFrame, IReadOnlyList<RecordedFrame> Frames, int OmittedFrames)
    {
        public IReadOnlyList<RecordedBreakpointHit> BreakpointHits { get; init; } = [];
        public int OmittedBreakpointHits { get; init; }
        public long RunNumber { get; init; } = 1;
        public string RunLabel => $"Run {RunNumber}";
        public string Label => $"Stop {Number}";
        public string TimestampLabel => Timestamp.ToLocalTime().ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture);
        public string Location => ExecutionFrame.Location;
        public OwnedSourceExcerpt? Source => ExecutionFrame.Source;
        public IReadOnlyList<RecordedLocal> Locals => ExecutionFrame.Locals;
        public int OmittedLocals => ExecutionFrame.OmittedLocals;
        public bool HasVerifiedLocals => ExecutionFrame.HasVerifiedLocals;
    }

    public sealed record RecordedBreakpointHit(int Id, string Kind, string Target, string TargetLabel, int HitCount, string? Location,
        string? Access, string? HitRule, string? Condition, bool HasCustomAction)
    {
        public string HitCountText => HitCount > 0 ? HitCount.ToString(CultureInfo.InvariantCulture) : "Unavailable";
        public string Details => string.Join('\n', new string?[]
        {
            $"Breakpoint #{Id}  /  {Kind}  /  Hit count: {HitCountText}",
            HitRule is not null ? $"Hit rule: {HitRule}" : null, Condition is not null ? $"Condition: {Condition}" : null,
            HasCustomAction ? "Custom action (not captured)" : null, Access is not null ? $"Access: {Access}" : null,
            $"Target: {Target}", Location is not null && Location != Target ? $"Scope: {Location}" : null
        }.OfType<string>());
    }

    public sealed record RecordedFrame(int Index, bool IsExecution, string Function, string Location,
        OwnedSourceExcerpt? Source, IReadOnlyList<RecordedLocal> Locals, int OmittedLocals, bool HasVerifiedLocals)
    {
        internal RecordedSourceTarget? JumpTarget { get; init; }
        public string Role => IsExecution ? "Execution" : "Caller";
        public string Ordinal => Index < 0 ? Role : $"#{Index}";
        public string PickerLabel => $"{Ordinal}  {Function}";
        public string Details => $"{Role} frame  /  {Function}\n{Location}";
        public string LocalsNotice => !HasVerifiedLocals ? "No verified locals for this frame."
            : OmittedLocals > 0 ? $"{Locals.Count} shown, {OmittedLocals} omitted"
            : Locals.Count switch
            {
                0 => "No locals in this frame",
                1 => "1 captured local",
                _ => $"{Locals.Count} captured locals"
            };
    }

    internal sealed record RecordedSourceTarget(string Path, int Line, int Column, string Fingerprint);

    public sealed record RecordedLocal(string Name, string Type, string Value, string? Change, string? Previous)
    {
        internal bool HasCompleteName { get; init; } = true;
        internal bool HasComparableValue { get; init; }
        internal DebugCapturedLocalStructure? Structure { get; init; }
        public string Details => Previous is null ? $"{Type}\n{Value}" : $"{Type}\n{Value}\nPrevious: {Previous}";
    }
}
