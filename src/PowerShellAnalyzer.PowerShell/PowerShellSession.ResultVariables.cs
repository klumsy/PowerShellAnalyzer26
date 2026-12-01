using System.Management.Automation;
using System.Management.Automation.Runspaces;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.PowerShell;

public sealed partial class PowerShellSession
{
    private sealed record ResultVariableAdmission(PowerShellSession Owner, long ExecutionVersion) : ResultVariableContext;

    public ResultVariableContext? CaptureResultVariableContext()
    {
        lock (_pipelineSync)
        {
            return !_disposed && _executionRequests == 0
                ? new ResultVariableAdmission(this, _executionRequestVersion) : null;
        }
    }

    public Task<ResultVariableAssignment> TryStoreResultVariableAsync(ResultVariableContext context, string name, object? value,
        CancellationToken cancellationToken = default) => Task.Run(async () =>
    {
        if (ResultVariableName.Normalize(name) is not { } normalized)
            return ResultVariableAssignment.InvalidName;
        if (context is not ResultVariableAdmission admission || !ReferenceEquals(admission.Owner, this))
            return ResultVariableAssignment.Unavailable;

        Task reservation;
        lock (_pipelineSync)
        {
            if (_disposed || _executionRequests != 0 || _executionRequestVersion != admission.ExecutionVersion)
                return ResultVariableAssignment.Unavailable;
            reservation = _executionGate.WaitAsync(cancellationToken);
        }
        await reservation.ConfigureAwait(false);
        try
        {
            lock (_pipelineSync)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (_disposed || _executionRequests != 0 || _executionRequestVersion != admission.ExecutionVersion ||
                    _runspace.RunspaceAvailability != RunspaceAvailability.Available || _runspace.Debugger.InBreakpoint)
                    return ResultVariableAssignment.Unavailable;

                var variables = _runspace.SessionStateProxy.PSVariable;
                return RunWithoutBreakpoints(() =>
                {
                    if (variables.Get(normalized) is not null)
                        return ResultVariableAssignment.ExistingVariable;
                    // Store the captured PSObject or collection itself. No source
                    // interpolation, enumeration, properties, or formatting.
                    variables.Set(new PSVariable(normalized, value));
                    return ResultVariableAssignment.Stored;
                });
            }
        }
        catch (RuntimeException)
        {
            return ResultVariableAssignment.Unavailable;
        }
        finally
        {
            _executionGate.Release();
        }
    }, cancellationToken);
}
