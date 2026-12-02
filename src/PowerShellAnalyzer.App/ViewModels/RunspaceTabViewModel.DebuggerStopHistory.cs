using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class RunspaceTabViewModel
{
    private readonly DebuggerStopArchive _debuggerStopArchive = new();
    private long _debuggerStopDeliveryId;

    public bool HasDebuggerStopHistory => _debuggerStopArchive.Count > 0;
    public bool CanBrowseDebuggerStopHistory => HasDebuggerStopHistory && !IsRetired && !IsDebuggerRunning && !HasPendingHostPrompt;

    internal IReadOnlyList<DebuggerStopArchive.RecordedStop> CaptureDebuggerStopHistory() => _debuggerStopArchive.Capture();

    internal void RecordDebuggerStop(long deliveryId, DebugStopInfo stop, DateTimeOffset timestamp)
    {
        if (stop.StopId <= 0) return;
        if (_debuggerStopDeliveryId != deliveryId)
        {
            _debuggerStopDeliveryId = deliveryId;
            _debuggerStopArchive.Clear();
        }

        var frame = stop.CallStack.FirstOrDefault(candidate => candidate.Index == stop.ActiveFrameIndex && !candidate.IsHostInfrastructure);
        var verified = !stop.IsAttachedRunspace && frame is { HasVerifiedLocalScope: true } &&
            (string.IsNullOrEmpty(stop.ScriptPath) || frame.Line == stop.Line && string.Equals(frame.ScriptPath, stop.ScriptPath,
                OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal));
        var source = verified ? OwnedSourceExcerpt.FromCapture(frame!.DataTips?.SourceText, stop.Line, false, stop.Column) : null;
        var locals = verified ? stop.Locals : [];
        var reason = string.IsNullOrWhiteSpace(DebuggerStopReason) ? "Debugger stop" : DebuggerStopReason;
        var location = DebuggerSourceLocation.FromStop(stop)?.DisplayText ?? "Source unavailable";
        if (_debuggerStopArchive.Record(stop.StopId, location, reason, frame?.FunctionName, timestamp, source,
            locals.Select(static local => new DebuggerStopArchive.RecordedLocal(local.Name, local.TypeName, local.DisplayValue,
                local.Change is { } change ? change.IsNew ? "New" : "Changed" : null, local.Change?.PreviousDisplayValue)
                { HasComparableValue = !local.IsTypeOnly && !local.IsSummary }), locals.Count, verified))
        {
            OnPropertyChanged(nameof(HasDebuggerStopHistory));
            OnPropertyChanged(nameof(CanBrowseDebuggerStopHistory));
        }
    }
}
