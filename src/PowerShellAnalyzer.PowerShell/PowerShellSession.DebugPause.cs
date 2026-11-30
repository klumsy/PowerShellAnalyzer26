using System.Management.Automation;
using System.Management.Automation.Language;

namespace PowerShellAnalyzer.PowerShell;

public sealed partial class PowerShellSession
{
    private volatile bool _debuggerPauseRequested;
    private ExecutionWrapper? _activeExecutionWrapper;

    public Task<bool> RequestDebuggerPauseAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        System.Management.Automation.PowerShell? invocation;
        lock (_pipelineSync)
        {
            invocation = _activePowerShell;
        }

        return invocation is null ? Task.FromResult(false) : Task.Run(() =>
        {
            lock (_pipelineSync)
            {
                if (_disposed || !ReferenceEquals(_activePowerShell, invocation) ||
                    ReferenceEquals(_pipelineStopRequested, invocation) || _debuggerEntry?.StopRequested == true ||
                    invocation.InvocationStateInfo.State != PSInvocationState.Running)
                {
                    return false;
                }

                var debugger = _runspace.Debugger;
                var reserved = false;
                try
                {
                    lock (_debugSync)
                    {
                        if (_debuggerPauseRequested || _isDebuggerStopped || debugger.InBreakpoint)
                        {
                            return false;
                        }

                        _debuggerPauseRequested = reserved = true;
                    }

                    // The SDK arms stepping; the pipeline thread owns the actual debugger stop.
                    debugger.SetDebuggerStepMode(true);
                    return true;
                }
                catch (Exception error) when (IsDebuggerSteppingFailure(error))
                {
                    if (reserved)
                    {
                        _debuggerPauseRequested = false;
                        ResetDebuggerStepping();
                    }
                    return false;
                }
            }
        }, cancellationToken);
    }

    private IScriptExtent? GetWrapperStepPosition(DebuggerStopEventArgs stop, string wrapperScript)
    {
        if (stop.Breakpoints.Count > 0 || !string.IsNullOrEmpty(stop.InvocationInfo.ScriptName))
        {
            return null;
        }

        var position = _runspace.Debugger.GetCallStack().FirstOrDefault()?.Position;
        return position?.StartScriptPosition.GetFullScript() == wrapperScript ? position : null;
    }

    private bool TrySkipPauseInfrastructureStep(DebuggerStopEventArgs stop, Debugger? attachedDebugger)
    {
        if (!_debuggerPauseRequested || stop.Breakpoints.Count > 0 || _activeExecutionWrapper is not { } wrapper ||
            (attachedDebugger ?? _runspace.Debugger).GetCallStack().FirstOrDefault()?.Position is not { } position)
        {
            return false;
        }

        var inWrapper = attachedDebugger is null && string.IsNullOrEmpty(stop.InvocationInfo.ScriptName) &&
            position.StartScriptPosition.GetFullScript() == wrapper.Script;
        if (inWrapper && position.StartOffset >= wrapper.BodyEnd)
        {
            // The invocation finished without another user statement. Do not stop in the formatter.
            stop.ResumeAction = DebuggerResumeAction.Continue;
            return true;
        }

        if ((inWrapper && (wrapper.IsFileInvocation || position.StartOffset < wrapper.BodyStart)) || position.Text.Trim() == "}")
        {
            // The engine also emits a sequence point at the closing brace of a function.
            stop.ResumeAction = DebuggerResumeAction.StepInto;
            return true;
        }

        return false;
    }

    private void DisarmPendingPauseBeforeStop()
    {
        // Native stepping can also arm an explicitly monitored child. Clear it before
        // canceling the controller, while the SDK still has the child on its list.
        if (_debuggerPauseRequested)
        {
            _debuggerPauseRequested = false;
            ResetDebuggerStepping();
        }
    }

    private string? ResetDebuggerStepping()
    {
        try
        {
            _runspace.Debugger.SetDebuggerStepMode(false);
            return null;
        }
        catch (Exception error) when (IsDebuggerSteppingFailure(error))
        {
            return error.Message;
        }
    }

    // The SDK can snapshot a nested debugger just before it is disposed.
    private static bool IsDebuggerSteppingFailure(Exception error) =>
        error is InvalidOperationException or NotSupportedException or NullReferenceException;

    private sealed record ExecutionWrapper(string Script, int BodyStart, int BodyEnd, bool IsFileInvocation);
}
