using System.Management.Automation;
using System.Management.Automation.Runspaces;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.PowerShell;

public sealed partial class PowerShellSession
{
    public Task<BreakpointInfo?> TryAddEditorLineBreakpointAsync(string sourcePath, int line, long? expectedStopId,
        bool deferBinding = false, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(line);
        return TryEditEditorBreakpointAsync<BreakpointInfo?>(() => AddOwnedLineBreakpoint(sourcePath, line, 0, deferBinding),
            expectedStopId, cancellationToken);
    }

    public Task<bool> TryRemoveEditorLineBreakpointAsync(int breakpointId, long? expectedStopId,
        CancellationToken cancellationToken = default) =>
        TryEditEditorBreakpointAsync(() => _runspace.Debugger.GetBreakpoint(breakpointId) is LineBreakpoint native &&
            GetWorkspaceBreakpointState(native) is not null && _runspace.Debugger.RemoveBreakpoint(native),
            expectedStopId, cancellationToken);

    private async Task<T> TryEditEditorBreakpointAsync<T>(Func<T> edit, long? expectedStopId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (expectedStopId is { } stopId)
        {
            Task<T>? request;
            lock (_debugSync)
            {
                if (!IsExpectedEditorBreakpointStop(stopId))
                {
                    return default!;
                }
                request = TryQueueDebuggerOperation(EditIfCurrent, cancellationToken, expectedStopId: stopId,
                    onRetired: static () => default!);
            }
            return request is null ? default! : await request.ConfigureAwait(false);

            T EditIfCurrent()
            {
                lock (_debugSync)
                {
                    if (!IsExpectedEditorBreakpointStop(stopId))
                    {
                        return default!;
                    }
                }
                // This callback cannot leave the stop until the edit returns. Native
                // breakpoint notifications must run without holding _debugSync.
                return edit();
            }
        }

        Task reservation;
        long executionVersion;
        bool reservedImmediately;
        lock (_pipelineSync)
        {
            // A script can be waiting for the gate before it publishes _activePowerShell.
            if (_disposed || _executionRequests != 0)
            {
                return default!;
            }
            executionVersion = _executionRequestVersion;
            reservation = _executionGate.WaitAsync(cancellationToken);
            reservedImmediately = reservation.IsCompletedSuccessfully;
        }

        await reservation.ConfigureAwait(false);
        try
        {
            lock (_pipelineSync)
            {
                // Allow a wait behind prompt/provider work, never across a script admission.
                if (_disposed || (!reservedImmediately && _executionRequestVersion != executionVersion))
                {
                    return default!;
                }
            }
            return await Task.Run(() =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                return !_disposed && _runspace.RunspaceStateInfo.State == RunspaceState.Opened &&
                    _runspace.RunspaceAvailability == RunspaceAvailability.Available && !_runspace.Debugger.InBreakpoint
                    ? edit() : default!;
            }, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _executionGate.Release();
        }
    }

    private bool IsExpectedEditorBreakpointStop(long stopId) =>
        stopId > 0 && !_disposed && _debugResumeSource?.Task.IsCompleted == false &&
        _completionDebugStop is { IsAttachedRunspace: false } stop && stop.StopId == stopId;
}
