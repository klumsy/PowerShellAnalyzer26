using System.Management.Automation;
using System.Management.Automation.Language;

namespace PowerShellAnalyzer.PowerShell;

public sealed partial class PowerShellSession
{
    private volatile bool _debuggerPauseRequested;
    private ExecutionWrapper? _activeExecutionWrapper;

    public Task<bool> RequestDebuggerPauseAsync(CancellationToken cancellationToken = default) =>
        RequestDebuggerPauseCoreAsync(null, cancellationToken);

    private Task<bool> RequestDebuggerPauseCoreAsync(OwnedDebugLease? lease, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var invocation = _activePowerShell;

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
                if (lease is null && _activePickerAttachTarget is { } pickerTarget)
                {
                    return TryArmPickerAttachBreak(pickerTarget);
                }
                var reserved = false;
                try
                {
                    lock (_debugSync)
                    {
                        if (_debuggerPauseRequested || _isDebuggerStopped || debugger.InBreakpoint ||
                            (lease is null ? _activeOwnedDebugInvocation is not null :
                                !OwnsRunningInvocation(lease) || !lease.Invocation.EntryPublished || HasOwnedHostPrompt(lease) ||
                                lease.Invocation.EvaluatingCondition is not null))
                        {
                            return false;
                        }

                        _debuggerPauseRequested = reserved = true;
                        if (lease is not null)
                        {
                            lease.Invocation.PauseArming = true;
                        }
                    }

                    if (lease is not null)
                    {
                        if (OwnedDebuggerLocalPause.TryArm(debugger))
                        {
                            lease.Invocation.UsedLocalPause = true;
                            return true;
                        }

                        _debuggerPauseRequested = false;
                        return false;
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
                        if (lease is null)
                        {
                            ResetDebuggerStepping();
                        }
                        else
                        {
                            OwnedDebuggerLocalPause.Disarm(debugger);
                        }
                    }
                    return false;
                }
                finally
                {
                    if (reserved && lease is not null)
                    {
                        lock (_debugSync)
                        {
                            lease.Invocation.PauseArming = false;
                        }
                    }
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

    private bool TrySkipPauseInfrastructureStep(DebuggerStopEventArgs stop, Debugger? attachedDebugger, OwnedDebugInvocation? owned)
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
            if (owned is null)
            {
                stop.ResumeAction = DebuggerResumeAction.StepInto;
            }
            else
            {
                lock (_debugSync)
                {
                    if (_debuggerPauseRequested && owned.Lease is { } lease && OwnsRunningInvocation(lease))
                    {
                        // The SDK applies this action after our callback returns. Do not
                        // accept a running detach until its next stop has been published.
                        owned.PauseStepOutPending = true;
                        stop.ResumeAction = DebuggerResumeAction.StepOut;
                    }
                    else
                    {
                        stop.ResumeAction = DebuggerResumeAction.Continue;
                    }
                }
            }
            return true;
        }

        return false;
    }

    private void DisarmPendingPauseBeforeStop()
    {
        // Native stepping can also arm an explicitly monitored child. Clear it before
        // canceling the controller, while the SDK still has the child on its list.
        if (!DisarmPickerAttachBreak() && _debuggerPauseRequested)
        {
            _debuggerPauseRequested = false;
            if (_activeOwnedDebugInvocation is not { } owned)
            {
                ResetDebuggerStepping();
            }
            else
            {
                OwnedDebuggerLocalPause.Disarm(_runspace.Debugger, owned.PauseStepOutPending);
            }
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

    private sealed record ExecutionWrapper(string Script, int BodyStart, int BodyEnd, bool IsFileInvocation,
        PSVariable? ErrorPolicy = null);
}
