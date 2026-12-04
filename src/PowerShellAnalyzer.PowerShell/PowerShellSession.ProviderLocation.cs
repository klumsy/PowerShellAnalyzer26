using System.Management.Automation;
using System.Management.Automation.Runspaces;
using Microsoft.PowerShell.Commands;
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
        CancellationToken cancellationToken = default) => string.IsNullOrWhiteSpace(literalPath)
        ? Task.FromResult(ProviderLocationChange.Unavailable)
        : RunIdleProviderQueryAsync(context, ProviderLocationChange.Unavailable, () =>
        {
            using var pipeline = BuildLiteralLocationPipeline(literalPath);
            pipeline.AddParameter("PassThru");
            var result = RunWithoutBreakpoints(() => pipeline.Invoke());
            return result.FirstOrDefault()?.BaseObject is PathInfo location
                ? new(location.Path, null)
                : new(null, "PowerShell did not return a working location.");
        }, error => new(null, error.ErrorRecord?.ToString() ?? error.Message), cancellationToken);

    public Task<string?> TryGetFileSystemLocationAsync(ProviderLocationContext context, CancellationToken cancellationToken = default) =>
        RunIdleProviderQueryAsync(context, (string?)null, () => ReadCurrentFileSystemDirectory() is { } path && Path.IsPathFullyQualified(path)
            ? path : null, _ => null, cancellationToken);

    private string? ReadCurrentFileSystemDirectory()
    {
        // Use the active provider, not the last FileSystem location. Named drives have a separate physical path.
        var location = _runspace.SessionStateProxy.Path.CurrentLocation;
        return location.Provider?.ImplementingType == typeof(FileSystemProvider) ? location.ProviderPath : null;
    }

    private Task<T> RunIdleProviderQueryAsync<T>(ProviderLocationContext context, T unavailable, Func<T> invoke,
        Func<RuntimeException, T> onError, CancellationToken cancellationToken) => Task.Run(async () =>
    {
        if (context is not ProviderLocationAdmission admission || !ReferenceEquals(admission.Owner, this)) return unavailable;

        Task reservation;
        lock (_pipelineSync)
        {
            if (!IsIdle()) return unavailable;
            reservation = _executionGate.WaitAsync(cancellationToken);
        }

        await reservation.ConfigureAwait(false);
        try
        {
            lock (_pipelineSync)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!IsIdle() || _runspace.RunspaceAvailability != RunspaceAvailability.Available || _runspace.Debugger.InBreakpoint)
                    return unavailable;
            }

            // Keep the execution gate, not the admission lock, while calling the provider.
            return invoke();
        }
        catch (RuntimeException error)
        {
            return onError(error);
        }
        finally
        {
            _executionGate.Release();
        }

        bool IsIdle() => !_disposed && _executionRequests == 0 && _executionRequestVersion == admission.ExecutionVersion;
    }, cancellationToken);
}
