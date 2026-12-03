using System.Management.Automation.Runspaces;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.PowerShell;

public sealed partial class PowerShellSession
{
    public Task<CapturedPropertyComparison.Pair?> CompareStoredOutputsAsync(string baselineLabel, object? baseline,
        string currentLabel, object? current, CancellationToken cancellationToken = default) => Task.Run(async () =>
    {
        Task reservation;
        long execution;
        lock (_pipelineSync)
        {
            if (_disposed || _executionRequests != 0) return null;
            execution = _executionRequestVersion;
            reservation = _executionGate.WaitAsync(cancellationToken);
        }

        await reservation.ConfigureAwait(false);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!IsIdle()) return null;
            var capture = CapturedPropertyComparison.CompareStoredOutputs(baselineLabel, baseline, currentLabel, current, cancellationToken);
            return IsIdle() ? capture : null;
        }
        finally { _executionGate.Release(); }

        bool IsIdle()
        {
            lock (_pipelineSync)
            {
                return !_disposed && _executionRequests == 0 && _executionRequestVersion == execution &&
                    _runspace.RunspaceAvailability == RunspaceAvailability.Available && !_runspace.Debugger.InBreakpoint;
            }
        }
    }, cancellationToken);
}
