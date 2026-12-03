using System.Management.Automation;

namespace PowerShellAnalyzer.PowerShell;

public sealed partial class PowerShellSession
{
    public Task<bool> TryStopExecutionAsync(Guid executionId, CancellationToken cancellationToken = default) => Task.Run(async () =>
    {
        System.Management.Automation.PowerShell pipeline;
        lock (_pipelineSync)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_disposed || executionId == Guid.Empty || _activeForegroundExecutionId != executionId ||
                _activePowerShell is not { } active || ReferenceEquals(_pipelineStopRequested, active) ||
                active.InvocationStateInfo.State is not (PSInvocationState.NotStarted or PSInvocationState.Running))
                return false;

            lock (_debugSync)
            {
                // An ordinary run can still have hit a breakpoint while the review was open.
                if (_debugResumeSource is not null) return false;
                pipeline = _pipelineStopRequested = active;
            }
            _hostInteraction?.Retire();
            _activeEventWriter?.StopDataAdmission();
        }

        // StopPipelineAsync checks this same native pipeline again before BeginStop.
        try
        {
            await StopPipelineAsync(pipeline).ConfigureAwait(false);
        }
        catch (RuntimeException error)
        {
            throw new InvalidOperationException("PowerShell could not stop the reviewed invocation.", error);
        }
        return true;
    }, cancellationToken);
}
