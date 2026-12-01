using System.Collections.Concurrent;
using System.Management.Automation;
using System.Management.Automation.Runspaces;
using System.Runtime.CompilerServices;
using Microsoft.PowerShell.Commands;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.PowerShell;

public sealed partial class PowerShellSession
{
    private static readonly ConditionalWeakTable<Runspace, PowerShellSession> AnalyzerRunspaces = new();
    private static readonly ConcurrentDictionary<Guid, byte> PickerAttachReservations = new();
    private static readonly CmdletInfo LookupLocalAttachTarget = new("Get-Runspace", typeof(GetRunspaceCommand));
    private static readonly CmdletInfo AttachNativeRunspace = new("Debug-Runspace", typeof(DebugRunspaceCommand));

    private volatile Runspace? _activePickerAttachTarget;
    private Debugger? _pendingPickerAttachBreak;

    internal static bool OwnsNativeRunspace(Runspace candidate) => AnalyzerRunspaces.TryGetValue(candidate, out _);

    internal static bool CanPickAttachTarget(Runspace candidate) =>
        !PickerAttachReservations.ContainsKey(candidate.InstanceId) && IsAvailableAttachTarget(candidate);

    private static bool IsAvailableAttachTarget(Runspace candidate) =>
        candidate.ConnectionInfo is null && !OwnsNativeRunspace(candidate) &&
        candidate.RunspaceStateInfo.State == RunspaceState.Opened && candidate.RunspaceAvailability == RunspaceAvailability.Busy &&
        !candidate.IsRemoteDebuggerAttached && candidate.Debugger is { InBreakpoint: false };

    private Runspace ResolvePickerAttachTarget(LocalRunspaceAttachTarget target)
    {
        using var lookup = System.Management.Automation.PowerShell.Create();
        lookup.Runspace = _runspace;
        lookup.AddCommand(LookupLocalAttachTarget).AddParameter(nameof(GetRunspaceCommand.InstanceId), target.InstanceId);
        var found = lookup.Invoke<Runspace>();
        if (lookup.HadErrors || found.Count != 1 || found[0] is not { } candidate || candidate.InstanceId != target.InstanceId ||
            candidate.Id != target.NativeId || !IsAvailableAttachTarget(candidate))
        {
            throw new InvalidOperationException("The selected runspace is no longer an attachable local target. Refresh Local Runspaces.");
        }
        return candidate;
    }

    private void ArmPickerBreakWhenAttached(System.Management.Automation.PowerShell invocation, IAsyncResult completion,
        Runspace target, Action<SessionEvent> publish)
    {
        // Debug-Runspace -BreakAll leaves a pending child step when its controller stops.
        // Wait for native attachment, then own the exact child step under the same gate as Stop.
        while (!completion.IsCompleted && !_disposed)
        {
            lock (_pipelineSync)
            {
                if (!ReferenceEquals(_activePowerShell, invocation) || ReferenceEquals(_pipelineStopRequested, invocation))
                {
                    return;
                }
                if (target.IsRemoteDebuggerAttached)
                {
                    if (TryArmPickerAttachBreak(target))
                    {
                        publish(new InformationReceivedEvent("Attached. Waiting for the next PowerShell statement.", DateTimeOffset.UtcNow));
                    }
                    return;
                }
            }
            Thread.Sleep(10);
        }
    }

    // Caller holds _pipelineSync, so a pending step and a controller Stop cannot overtake one another.
    private bool TryArmPickerAttachBreak(Runspace target)
    {
        if (!target.IsRemoteDebuggerAttached || target.Debugger is not { InBreakpoint: false } debugger)
        {
            return false;
        }
        lock (_debugSync)
        {
            if (_debuggerPauseRequested || _isDebuggerStopped)
            {
                return false;
            }
            _pendingPickerAttachBreak = debugger;
            _debuggerPauseRequested = true;
        }

        try
        {
            debugger.SetDebuggerStepMode(true);
            return true;
        }
        catch (Exception error) when (IsDebuggerSteppingFailure(error))
        {
            DisarmPickerAttachBreak();
            return false;
        }
    }

    private bool DisarmPickerAttachBreak()
    {
        Debugger? pending;
        lock (_debugSync)
        {
            pending = _pendingPickerAttachBreak;
            if (pending is null)
            {
                return false;
            }
            _pendingPickerAttachBreak = null;
            _debuggerPauseRequested = false;
        }
        try
        {
            pending.SetDebuggerStepMode(false);
        }
        catch (Exception error) when (IsDebuggerSteppingFailure(error))
        {
            // The native target may have exited as the controller was canceled.
        }
        return true;
    }
}
