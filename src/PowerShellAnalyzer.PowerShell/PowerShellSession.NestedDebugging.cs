using System.Management.Automation;
using System.Management.Automation.Runspaces;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.PowerShell;

public sealed partial class PowerShellSession
{
    private enum DebuggerStopProvenance { Unverified, Local, Attached }

    private Debugger? _attachedStopDebugger;
    private TaskCompletionSource? _attachedCallbackExit;

    public async Task DetachDebuggerAsync(DebugStopInfo stop, CancellationToken cancellationToken = default)
    {
        if (!await TryDetachDebuggerAsync(stop, cancellationToken).ConfigureAwait(false))
        {
            throw new InvalidOperationException("The attached debugger stop has changed or is already resuming.");
        }
    }

    public Task<bool> TryDetachDebuggerAsync(DebugStopInfo stop, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stop);
        cancellationToken.ThrowIfCancellationRequested();

        return TryQueueDebuggerOperation(() =>
        {
            if (_attachedStopDebugger is null || ExecuteDebuggerCommandWhileStopped("detach", stop.ActiveFrameIndex) is not { } result)
            {
                return false;
            }

            if (result.DebuggerResumeAction != DebugResumeActionKind.Continue)
            {
                throw new InvalidOperationException(result.Errors.FirstOrDefault() ?? "PowerShell did not detach the debugger.");
            }

            return true;
        }, cancellationToken, expectedStopId: stop.StopId, onRetired: static () => false) ?? Task.FromResult(false);
    }

    private async Task StopForDisposalAsync()
    {
        Task? attachedStopExit;
        NativePausedWatchEvaluation? console;
        (OwnedDebugLease Lease, NativePausedWatchEvaluation Evaluation)? ownedConsole;
        lock (_debugSync)
        {
            console = _workbenchConsoleEvaluation;
            ownedConsole = _activeOwnedDebugInvocation is { Lease: { } lease } owner &&
                (owner.ImmediateEvaluation ?? owner.ImmediateCompletion) is { } evaluation ? (lease, evaluation) : null;
            attachedStopExit = _attachedCallbackExit?.Task;
            if (attachedStopExit is not null)
            {
                // Disposing the controller must not choose Stop for an independently owned child.
                _debugResumeSource?.TrySetResult(DebugResumeActionKind.Continue);
            }
        }

        if (attachedStopExit is not null)
        {
            try
            {
                await Task.Run(() => (_activeProcessAttachBridge?.Debugger ?? _runspace.Debugger).StopProcessCommand()).ConfigureAwait(false);
            }
            catch (InvalidOperationException)
            {
                // The debugger command or stop may already have ended.
            }
        }

        if (console is not null)
        {
            await InterruptDebuggerConsoleCommandAsync(console.StopId, console.Id, disposing: true).ConfigureAwait(false);
        }
        if (ownedConsole is { } owned)
        {
            await TryInterruptOwnedConsoleAsync(owned.Lease, owned.Evaluation.StopId, owned.Evaluation.Id, disposing: true)
                .ConfigureAwait(false);
        }

        await StopAsync().ConfigureAwait(false);
        if (attachedStopExit is not null)
        {
            await attachedStopExit.ConfigureAwait(false);
        }
    }

    private DebuggerStopProvenance ClassifyDebuggerStop(object? sender, DebuggerStopEventArgs stop, out Debugger? attachedDebugger)
    {
        attachedDebugger = null;
        if (_activeProcessAttachBridge is { } bridge && ReferenceEquals(sender, bridge.Debugger) && bridge.Debugger.InBreakpoint &&
            stop.InvocationInfo is not null)
        {
            attachedDebugger = bridge.Debugger;
            return DebuggerStopProvenance.Attached;
        }
        var controller = _runspace.Debugger;
        // The controller raises both local and forwarded events. The SDK keeps a copy
        // of each stop with the same InvocationInfo, and forwards on the child's thread.
        if (!ReferenceEquals(sender, controller) ||
            Runspace.DefaultRunspace is not { ConnectionInfo: null } target || !Runspace.CanUseDefaultRunspace ||
            stop.InvocationInfo is not { } invocation ||
            !ReferenceEquals(controller.GetDebuggerStopArgs()?.InvocationInfo, invocation))
        {
            return DebuggerStopProvenance.Unverified;
        }

        if (_activePickerAttachTarget is { } verifiedTarget && !ReferenceEquals(verifiedTarget, target))
        {
            return DebuggerStopProvenance.Unverified;
        }

        if (ReferenceEquals(target, _runspace))
        {
            return DebuggerStopProvenance.Local;
        }

        var debugger = target.Debugger;
        if (!ReferenceEquals(debugger.GetDebuggerStopArgs()?.InvocationInfo, invocation))
        {
            return DebuggerStopProvenance.Unverified;
        }

        attachedDebugger = debugger;
        return DebuggerStopProvenance.Attached;
    }
}
