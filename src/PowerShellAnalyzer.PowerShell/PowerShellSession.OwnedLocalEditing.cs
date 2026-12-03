using System.Management.Automation;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.PowerShell;

public sealed partial class PowerShellSession
{
    internal Task<DebuggerLocalEditResult> SetOwnedLocalValueAsync(OwnedDebugLease lease, long stopId, int frameIndex,
        DebugVariableInfo local, string literal, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (frameIndex != 0 || !local.CanSetValue || local.RawValue is not { } before ||
            !IsDebuggerEditableScalar(before.GetType()))
            return Task.FromResult(RetiredLocalEdit);

        lock (_debugSync)
        {
            if (!TryClaim(out _, out _) || lease.Invocation.HasPausedEvaluation)
                return Task.FromResult(RetiredLocalEdit);

            var request = new DebuggerRequest<DebuggerLocalEditResult>(ApplyAtStop, token, static () => RetiredLocalEdit);
            _debugCommandQueue.Enqueue(request);
            return request.Completion.Task;
        }

        bool TryClaim(out DebugStopInfo stop, out DebuggerLocalEditSlot slot)
        {
            if (OwnsRunningInvocation(lease) && _debugResumeSource?.Task.IsCompleted == false &&
                _completionDebugStop is { ActiveFrameIndex: 0, IsAttachedRunspace: false } current && current.StopId == stopId &&
                _debuggerLocalEditSlots?.TryGetValue(local, out var captured) == true)
            {
                stop = current;
                slot = captured;
                return true;
            }

            stop = null!;
            slot = null!;
            return false;
        }

        DebuggerLocalEditResult ApplyAtStop()
        {
            DebugStopInfo original;
            DebuggerLocalEditSlot slot;
            lock (_debugSync)
            {
                if (!TryClaim(out original, out slot) || lease.Invocation.HasPausedEvaluation)
                    return RetiredLocalEdit;
                lease.Invocation.EditingLocal = true;
            }

            try
            {
                if (!TryParseDebuggerScalar(literal, before.GetType(), out var value))
                    return new(false, $"Enter a valid {before.GetType().Name} literal.");

                return RunPrivateInspectorOperation(() =>
                {
                    var debugger = _runspace.Debugger;
                    if (debugger.GetDebuggerStopArgs() is not { } args || debugger.GetCallStack().FirstOrDefault() is not { } active ||
                        !OwnsEditableLocalScope(active))
                        return RetiredLocalEdit;

                    var variable = GetVerifiedDebuggerScope(1, active)?.FirstOrDefault(candidate =>
                        candidate.Name.Equals(local.Name, StringComparison.OrdinalIgnoreCase) &&
                        SameEditableLocal(slot.Variable, candidate) && CanEditDebuggerLocal(candidate, local));
                    lock (_debugSync)
                    {
                        token.ThrowIfCancellationRequested();
                        if (variable is null || !TryClaim(out _, out _))
                            return RetiredLocalEdit;
                        if (!SameEditableScalar(before, variable.Value))
                            return new(false, "The stored value changed after this capture. Step to refresh Locals before editing it.");
                        if (SameEditableScalar(before, value))
                            return new DebuggerLocalEditResult(true);

                        try
                        {
                            variable.Value = value;
                        }
                        catch (Exception error) when (error is RuntimeException or InvalidCastException)
                        {
                            return new DebuggerLocalEditResult(false, error.Message);
                        }
                    }

                    var scopes = new Dictionary<int, PSVariable[]>();
                    // Keep native slots inside this callback and publish a new detached view of the same stop.
                    var snapshot = BuildDebugStopInfo(args, null, newStop: false, readOnlySnapshot: true, ownedWatchScopes: scopes);
                    var refreshed = original with { CallStack = snapshot.CallStack, Locals = snapshot.Locals };
                    lock (_debugSync)
                    {
                        _currentDebugStopInfo = _completionDebugStop = refreshed;
                        _ownedWatchScopes = scopes;
                    }
                    return new DebuggerLocalEditResult(true, RefreshedStop: refreshed);
                });
            }
            finally
            {
                lock (_debugSync)
                    lease.Invocation.EditingLocal = false;
            }
        }
    }
}
