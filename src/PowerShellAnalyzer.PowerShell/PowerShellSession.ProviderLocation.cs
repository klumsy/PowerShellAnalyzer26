using System.Management.Automation;
using System.Management.Automation.Runspaces;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.PowerShell;

public sealed partial class PowerShellSession
{
    private sealed record ProviderLocationAdmission(PowerShellSession Owner, long ExecutionVersion) : ProviderLocationContext;

    public ProviderLocationContext? CaptureProviderLocationContext()
    {
        lock (_pipelineSync)
        {
            return !_disposed && _executionRequests == 0
                ? new ProviderLocationAdmission(this, _executionRequestVersion) : null;
        }
    }

    public Task<ProviderLocationChange> TrySetProviderLocationAsync(ProviderLocationContext context, string literalPath,
        CancellationToken cancellationToken = default) => Task.Run(async () =>
    {
        if (string.IsNullOrWhiteSpace(literalPath) ||
            context is not ProviderLocationAdmission admission || !ReferenceEquals(admission.Owner, this))
            return ProviderLocationChange.Unavailable;

        Task reservation;
        lock (_pipelineSync)
        {
            if (!IsIdle()) return ProviderLocationChange.Unavailable;
            reservation = _executionGate.WaitAsync(cancellationToken);
        }

        await reservation.ConfigureAwait(false);
        try
        {
            lock (_pipelineSync)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!IsIdle() || _runspace.RunspaceAvailability != RunspaceAvailability.Available || _runspace.Debugger.InBreakpoint)
                    return ProviderLocationChange.Unavailable;
            }

            // Keep the execution gate, not the admission lock, while calling the provider.
            using var pipeline = BuildLiteralLocationPipeline(literalPath);
            pipeline.AddParameter("PassThru");
            var result = RunWithoutBreakpoints(() => pipeline.Invoke());
            return result.FirstOrDefault()?.BaseObject is PathInfo location
                ? new(location.Path, null)
                : new(null, "PowerShell did not return a working location.");
        }
        catch (RuntimeException error)
        {
            return new(null, error.ErrorRecord?.ToString() ?? error.Message);
        }
        finally
        {
            _executionGate.Release();
        }

        bool IsIdle() => !_disposed && _executionRequests == 0 && _executionRequestVersion == admission.ExecutionVersion;
    }, cancellationToken);
}
