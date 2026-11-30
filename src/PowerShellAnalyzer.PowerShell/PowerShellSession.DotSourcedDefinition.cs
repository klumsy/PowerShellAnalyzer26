using System.Management.Automation;
using System.Management.Automation.Runspaces;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.PowerShell;

public sealed partial class PowerShellSession
{
    public Task<DotSourcedDefinitionLocation?> GetDotSourcedDefinitionAsync(
        DotSourcedDefinitionRequest request, CancellationToken cancellationToken = default) =>
        Task.Run(() => FindDotSourcedDefinition(request, cancellationToken), cancellationToken);

    private DotSourcedDefinitionLocation? FindDotSourcedDefinition(
        DotSourcedDefinitionRequest request, CancellationToken cancellationToken)
    {
        if (DotSourcedDefinitionResolver.ProjectDefinition(request, cancellationToken) is not { } projection)
        {
            return null;
        }

        cancellationToken.ThrowIfCancellationRequested();
        lock (_pipelineSync)
        {
            if (_disposed || _isDebuggerStopped || _activePowerShell is not null || !_executionGate.Wait(0, cancellationToken))
            {
                return null;
            }
        }

        try
        {
            if (_runspace.RunspaceAvailability != RunspaceAvailability.Available)
            {
                return null;
            }

            // Only loaded, in-memory entries. Do not follow aliases or probe PATH,
            // module discovery hooks, or script metadata for an editor-only jump.
            var commands = _runspace.SessionStateProxy.InvokeCommand;
            const CommandTypes kinds = CommandTypes.Alias | CommandTypes.Function | CommandTypes.Filter |
                CommandTypes.Cmdlet | CommandTypes.Configuration;
            var shadowed = commands.GetCommands(projection.Location.Name, kinds, nameIsPattern: false)
                .Any(static command => command.Visibility == SessionStateEntryVisibility.Public);
            var location = shadowed ? null : projection.GetCurrentLocation(cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            lock (_pipelineSync)
            {
                return _disposed ? null : location;
            }
        }
        catch (RuntimeException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return null;
        }
        finally
        {
            _executionGate.Release();
        }
    }
}
