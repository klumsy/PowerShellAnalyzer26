using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.PowerShell;

public sealed partial class PowerShellSession
{
    internal OwnedDebuggerSourceCapture? ReadOwnedCapturedSource(OwnedDebugLease lease, long stopId, int frameIndex,
        CancellationToken token)
    {
        lock (_debugSync)
        {
            token.ThrowIfCancellationRequested();
            if (stopId <= 0 || !OwnsRunningInvocation(lease) || _attachedStopDebugger is not null ||
                _debugResumeSource?.Task.IsCompleted != false ||
                _completionDebugStop is not { IsAttachedRunspace: false } stop || stop.StopId != stopId)
            {
                return null;
            }

            // The text is already captured; do not open the file or enter the debugger command queue.
            return stop.CallStack.FirstOrDefault(frame => frame.Index == frameIndex && !frame.IsHostInfrastructure)
                ?.DataTips?.SourceText is { Length: > 0 and <= OwnedDebuggerSourceCapture.CharacterLimit } source
                ? new(source) : null;
        }
    }
}
