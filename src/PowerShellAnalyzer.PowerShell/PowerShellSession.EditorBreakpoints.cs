using System.Management.Automation;
using System.Management.Automation.Runspaces;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.PowerShell;

public sealed partial class PowerShellSession
{
    private sealed record BreakpointEditAdmission(PowerShellSession Owner, long? StopId, long? IdleVersion)
        : BreakpointEditContext;

    public Task<BreakpointInfo?> TryAddEditorLineBreakpointAsync(string sourcePath, int line, long? expectedStopId,
        bool deferBinding = false, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(line);
        return TryEditBreakpointAsync<BreakpointInfo?>(() => AddOwnedLineBreakpoint(sourcePath, line, 0, deferBinding),
            expectedStopId, cancellationToken);
    }

    public Task<bool> TryRemoveEditorLineBreakpointAsync(int breakpointId, long? expectedStopId,
        CancellationToken cancellationToken = default) =>
        TryEditBreakpointAsync(() => _runspace.Debugger.GetBreakpoint(breakpointId) is LineBreakpoint native &&
            GetWorkspaceBreakpointState(native) is not null && _runspace.Debugger.RemoveBreakpoint(native),
            expectedStopId, cancellationToken);

    public Task<BreakpointInfo?> TryAddConfiguredLineBreakpointAsync(string sourcePath, int line, EditorLineBreakpointRule rule,
        BreakpointEditContext context, bool deferBinding = false, IReadOnlyList<BreakpointInfo>? displaced = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(line);
        ArgumentNullException.ThrowIfNull(rule);
        ArgumentOutOfRangeException.ThrowIfNegative(rule.Column);
        var pendingSourceRelocations = displaced?.ToArray() ?? [];
        return TryEditBreakpointAsync<BreakpointInfo?>(() =>
        {
            if (_runspace.Debugger.GetBreakpoints().OfType<LineBreakpoint>().Any(point =>
                point.Line == line && point.Column == rule.Column && SameBreakpointPath(sourcePath, point.Script) &&
                (GetTracepointRegistration(point) is not null) == (rule.Tracepoint is not null) &&
                !IsDisplaced(point))) return null;

            // Validate and install the final native action inside one admission. There is no unconditional intermediate point.
            var condition = string.IsNullOrWhiteSpace(rule.Condition) ? null : rule.Condition.Trim();
            var definition = new SavedWorkspaceBreakpoint(Name, BreakpointKind.Line, sourcePath, line, rule.Column, true,
                Condition: condition, Tracepoint: rule.Tracepoint, HitFilter: rule.HitFilter);
            return RestoreWorkspaceLineBreakpoint(definition, deferBinding || rule.Column > 0 ? null : line);

            // A moved editor anchor may still be bound at an earlier position until the next file launch.
            bool IsDisplaced(LineBreakpoint point) => GetWorkspaceBreakpointState(point) is not null &&
                pendingSourceRelocations.Any(expected => expected.Id == point.Id &&
                    ToBreakpointInfo(point) == (expected with { HitCount = point.HitCount }));
        }, context, cancellationToken);
    }

    public Task<bool> TryEditConfiguredLineBreakpointAsync(BreakpointInfo expected, EditorLineBreakpointRule rule,
        BreakpointEditContext context, CancellationToken cancellationToken = default) => TryEditBreakpointAsync(() =>
    {
        if (_runspace.Debugger.GetBreakpoint(expected.Id) is not LineBreakpoint current ||
            ToBreakpointInfo(current) != (expected with { HitCount = current.HitCount }) ||
            (expected.Tracepoint is not null) != (rule.Tracepoint is not null)) return false;

        if (rule.Tracepoint is { } trace)
        {
            if (!string.IsNullOrWhiteSpace(rule.Condition) || rule.HitFilter is not null)
                throw new ArgumentException("A tracepoint cannot also have a stop rule.", nameof(rule));
            return SetLineBreakpointTracepoint(expected.Id, trace);
        }
        return SetLineBreakpointPolicy(current, rule.Condition, rule.HitFilter);
    }, context, cancellationToken);

    public BreakpointEditContext? CaptureBreakpointEditContext(long? expectedStopId)
    {
        if (expectedStopId is { } stopId)
        {
            lock (_debugSync)
            {
                return IsExpectedLocalBreakpointStop(stopId) ? new BreakpointEditAdmission(this, stopId, null) : null;
            }
        }

        lock (_pipelineSync)
        {
            return _disposed || _executionRequests != 0 ? null : new BreakpointEditAdmission(this, null, _executionRequestVersion);
        }
    }

    public Task<IReadOnlyList<BreakpointInfo>?> TryCaptureIdleBreakpointSnapshotAsync(BreakpointEditContext context,
        CancellationToken cancellationToken = default) => context is BreakpointEditAdmission { StopId: null }
        ? TryEditBreakpointAsync<IReadOnlyList<BreakpointInfo>?>(GetBreakpointSnapshot, context, cancellationToken)
        : Task.FromResult<IReadOnlyList<BreakpointInfo>?>(null);

    public Task<BreakpointBatchResult?> TryChangeBreakpointsAsync(IReadOnlyList<BreakpointInfo> expected,
        BreakpointBatchChange change, BreakpointEditContext context, CancellationToken cancellationToken = default)
    {
        var selection = expected.ToArray();
        return TryEditBreakpointAsync<BreakpointBatchResult?>(() =>
        {
            if (selection.Length == 0 || !Enum.IsDefined(change))
            {
                return null;
            }

            // Validate every reviewed definition before editing any of them under this admission.
            var ids = new HashSet<int>();
            foreach (var point in selection)
            {
                if (!ids.Add(point.Id) || _runspace.Debugger.GetBreakpoint(point.Id) is not { } native ||
                    ToBreakpointInfo(native) != (point with { HitCount = native.HitCount }))
                {
                    return null;
                }
            }

            var changed = 0;
            var unchanged = 0;
            var enabled = change == BreakpointBatchChange.Enable;
            foreach (var point in selection)
            {
                if (change != BreakpointBatchChange.Remove && point.Enabled == enabled)
                {
                    unchanged++;
                }
                else if (change == BreakpointBatchChange.Remove ? RemoveBreakpoint(point.Id) : SetBreakpointEnabled(point.Id, enabled))
                {
                    changed++;
                }
            }
            return new(changed, unchanged, selection.Length - changed - unchanged);
        }, context, cancellationToken);
    }

    private Task<T> TryEditBreakpointAsync<T>(Func<T> edit, BreakpointEditContext context, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return context is BreakpointEditAdmission admission && ReferenceEquals(admission.Owner, this)
            ? TryEditBreakpointAsync(edit, admission.StopId, cancellationToken, admission.IdleVersion)
            : Task.FromResult<T>(default!);
    }

    private async Task<T> TryEditBreakpointAsync<T>(Func<T> edit, long? expectedStopId, CancellationToken cancellationToken,
        long? expectedIdleVersion = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (expectedStopId is { } stopId)
        {
            Task<T>? request;
            lock (_debugSync)
            {
                if (!IsExpectedLocalBreakpointStop(stopId))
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
                    if (!IsExpectedLocalBreakpointStop(stopId))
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
            if (_disposed || _executionRequests != 0 || (expectedIdleVersion is { } version && version != _executionRequestVersion))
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

    private bool IsExpectedLocalBreakpointStop(long stopId) =>
        stopId > 0 && !_disposed && _debugResumeSource?.Task.IsCompleted == false &&
        _completionDebugStop is { IsAttachedRunspace: false } stop && stop.StopId == stopId;
}
