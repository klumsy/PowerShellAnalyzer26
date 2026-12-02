using System.Management.Automation;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.PowerShell;

public sealed partial class PowerShellSession
{
    // Written and read under _pipelineSync, alongside the native invocation.
    private Guid? _activeDebugLaunchId;

    public Task<bool> TryStopDebugLaunchAsync(Guid launchId, CancellationToken cancellationToken = default) =>
        Task.Run(() => TryStopDebugLaunch(launchId, cancellationToken), cancellationToken);

    private bool TryStopDebugLaunch(Guid launchId, CancellationToken cancellationToken)
    {
        lock (_pipelineSync)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (launchId == Guid.Empty || _disposed || _activeDebugLaunchId != launchId ||
                _activePowerShell is not { } pipeline || pipeline.InvocationStateInfo.State != PSInvocationState.Running)
            {
                return false;
            }

            bool stoppedAtBreakpoint;
            lock (_debugSync)
            {
                if (_activeOwnedDebugInvocation is not null || _attachedStopDebugger is not null ||
                    _workbenchWatchEvaluation is not null || _workbenchConsoleEvaluation is not null ||
                    ReferenceEquals(_pipelineStopRequested, pipeline) || _debugResumeSource?.Task.IsCompleted == true)
                {
                    return false;
                }

                // Also covers a breakpoint still being published: its callback observes this request.
                _pipelineStopRequested = pipeline;
                _activeEventWriter?.StopDataAdmission();
                stoppedAtBreakpoint = _debugResumeSource?.TrySetResult(DebugResumeActionKind.Stop) == true;
                if (stoppedAtBreakpoint)
                    InterruptWorkbenchCompletionOnResume();
            }

            _hostInteraction?.Retire();
            if (!stoppedAtBreakpoint)
            {
                DisarmPendingPauseBeforeStop();
                pipeline.BeginStop(null, null);
            }
            return true;
        }
    }
}
