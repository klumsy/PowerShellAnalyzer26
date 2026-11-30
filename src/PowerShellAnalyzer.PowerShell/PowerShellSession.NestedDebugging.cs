using System.Management.Automation;
using System.Management.Automation.Runspaces;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.PowerShell;

public sealed partial class PowerShellSession
{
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
        lock (_debugSync)
        {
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
                await Task.Run(() => _runspace.Debugger.StopProcessCommand()).ConfigureAwait(false);
            }
            catch (InvalidOperationException)
            {
                // The debugger command or stop may already have ended.
            }
        }

        await StopAsync().ConfigureAwait(false);
        if (attachedStopExit is not null)
        {
            await attachedStopExit.ConfigureAwait(false);
        }
    }

    private Debugger? FindAttachedStopDebugger(DebuggerStopEventArgs stop)
    {
        // The engine forwards a local nested stop on the child's execution thread.
        // Match the original invocation; the thread default alone is not a stop token.
        var target = Runspace.DefaultRunspace;
        if (target is not { ConnectionInfo: null } || ReferenceEquals(target, _runspace))
        {
            return null;
        }

        var debugger = target.Debugger;
        return ReferenceEquals(debugger.GetDebuggerStopArgs()?.InvocationInfo, stop.InvocationInfo) ? debugger : null;
    }
}
