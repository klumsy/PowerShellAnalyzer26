using System.Management.Automation;
using System.Management.Automation.Runspaces;

namespace PowerShellAnalyzer.PowerShell;

public sealed partial class PowerShellSession
{
    private sealed record WorkspaceBreakpointState(Breakpoint Native, bool DesiredEnabled, bool IsBindingSuppressed)
    {
        public bool IsEffectivelyEnabled(bool muted) => DesiredEnabled && !IsBindingSuppressed && !muted;
    }

    private readonly Dictionary<int, WorkspaceBreakpointState> _workspaceBreakpoints = [];
    private volatile bool _workspaceBreakpointsMuted;

    public bool WorkspaceBreakpointsMuted => _workspaceBreakpointsMuted;

    public async Task<bool> TrySetWorkspaceBreakpointsMutedAsync(bool muted, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_pipelineSync)
        {
            // Reserve at submission, not on the worker or through the stopped command queue.
            if (_disposed || _activePowerShell is not null || !_executionGate.Wait(0, cancellationToken))
            {
                return false;
            }
        }

        try
        {
            return await Task.Run(() =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (_disposed || _runspace.RunspaceStateInfo.State != RunspaceState.Opened ||
                    _runspace.RunspaceAvailability != RunspaceAvailability.Available)
                {
                    return false;
                }

                SetWorkspaceBreakpointsMuted(muted);
                return true;
            }, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _executionGate.Release();
        }
    }

    private void SetWorkspaceBreakpointsMuted(bool muted)
    {
        if (WorkspaceBreakpointsMuted == muted)
        {
            return;
        }

        var debugger = _runspace.Debugger;
        var owned = _workspaceBreakpoints.Values.Where(state =>
            ReferenceEquals(debugger.GetBreakpoint(state.Native.Id), state.Native)).ToArray();
        var changed = new List<(Breakpoint Native, bool WasEnabled)>();
        try
        {
            foreach (var state in owned)
            {
                var enabled = state.IsEffectivelyEnabled(muted);
                if (state.Native.Enabled != enabled)
                {
                    changed.Add((state.Native, state.Native.Enabled));
                    SetNativeBreakpointEnabled(state.Native, enabled);
                }
            }
        }
        catch
        {
            for (var index = changed.Count - 1; index >= 0; index--)
            {
                var (native, wasEnabled) = changed[index];
                if (ReferenceEquals(debugger.GetBreakpoint(native.Id), native))
                {
                    SetNativeBreakpointEnabled(native, wasEnabled);
                }
            }
            throw;
        }

        lock (_breakpointSync)
        {
            _workspaceBreakpointsMuted = muted;
            foreach (var state in owned)
            {
                PublishBreakpoint(state.Native);
            }
        }
    }

    private WorkspaceBreakpointState? GetWorkspaceBreakpointState(Breakpoint breakpoint) =>
        _workspaceBreakpoints.TryGetValue(breakpoint.Id, out var state) && ReferenceEquals(state.Native, breakpoint) ? state : null;

    private void UpdateWorkspaceBreakpointState(WorkspaceBreakpointState state)
    {
        SetNativeBreakpointEnabled(state.Native, state.IsEffectivelyEnabled(WorkspaceBreakpointsMuted));
        _workspaceBreakpoints[state.Native.Id] = state;
        PublishBreakpoint(state.Native);
    }

    private void SetNativeBreakpointEnabled(Breakpoint breakpoint, bool enabled)
    {
        var debugger = _runspace.Debugger;
        if (!ReferenceEquals(debugger.GetBreakpoint(breakpoint.Id), breakpoint))
        {
            throw new InvalidOperationException($"Breakpoint {breakpoint.Id} is no longer registered.");
        }
        if (breakpoint.Enabled == enabled)
        {
            return;
        }

        // Ignore our synchronous native notification; it changes effective state, not user intent.
        var previousUpdate = _replacingBreakpointId;
        _replacingBreakpointId = breakpoint.Id;
        try
        {
            var updated = enabled ? debugger.EnableBreakpoint(breakpoint) : debugger.DisableBreakpoint(breakpoint);
            if (!ReferenceEquals(updated, breakpoint) || breakpoint.Enabled != enabled)
            {
                throw new InvalidOperationException($"Could not {(enabled ? "enable" : "disable")} breakpoint {breakpoint.Id}.");
            }
        }
        finally
        {
            _replacingBreakpointId = previousUpdate;
        }
    }
}
