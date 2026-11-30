using System.Diagnostics;
using System.Management.Automation;
using System.Management.Automation.Runspaces;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.PowerShell;

public sealed partial class PowerShellSession
{
    public Task<BufferDefinitionLocation?> GetBufferDefinitionAsync(string scriptText, int caretOffset,
        DotSourcedDefinitionRequest? workspace = null, CancellationToken cancellationToken = default) =>
        Task.Run(async () =>
        {
            if (BufferDefinitionResolver.Resolve(scriptText, caretOffset, workspace, cancellationToken) is not { } location)
            {
                return null;
            }
            return await ConfirmDefinitionAsync(commands =>
                commands.GetCommands(location.Name, CommandTypes.Alias, nameIsPattern: false).Any(IsPublicCommand) ? null : location,
                cancellationToken).ConfigureAwait(false);
        }, cancellationToken);

    public Task<DotSourcedDefinitionLocation?> GetDotSourcedDefinitionAsync(
        DotSourcedDefinitionRequest request, CancellationToken cancellationToken = default) =>
        Task.Run(() => FindDotSourcedDefinition(request, cancellationToken), cancellationToken);

    private async Task<DotSourcedDefinitionLocation?> FindDotSourcedDefinition(
        DotSourcedDefinitionRequest request, CancellationToken cancellationToken)
    {
        if (DotSourcedDefinitionResolver.ProjectDefinition(request, cancellationToken) is not { } projection)
        {
            return null;
        }

        return await ConfirmDefinitionAsync(commands =>
        {
            const CommandTypes kinds = CommandTypes.Alias | CommandTypes.Function | CommandTypes.Filter |
                CommandTypes.Cmdlet | CommandTypes.Configuration;
            return commands.GetCommands(projection.Location.Name, kinds, nameIsPattern: false).Any(IsPublicCommand)
                ? null : projection.GetCurrentLocation(cancellationToken);
        }, cancellationToken).ConfigureAwait(false);
    }

    private static bool IsPublicCommand(CommandInfo command) => command.Visibility == SessionStateEntryVisibility.Public;

    private async Task<T?> ConfirmDefinitionAsync<T>(Func<CommandInvocationIntrinsics, T?> check, CancellationToken cancellationToken)
        where T : class
    {
        var handoff = Stopwatch.StartNew();
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            lock (_pipelineSync)
            {
                if (_disposed || _isDebuggerStopped || _activePowerShell is not null)
                {
                    return null;
                }
                if (_executionGate.Wait(0, cancellationToken))
                {
                    break;
                }
            }
            if (handoff.ElapsedMilliseconds >= 100)
            {
                return null;
            }
            await Task.Delay(10, cancellationToken).ConfigureAwait(false);
        }

        try
        {
            if (_runspace.RunspaceAvailability != RunspaceAvailability.Available)
            {
                return null;
            }

            // Only loaded, in-memory entries. Do not follow aliases or probe PATH,
            // module discovery hooks, or script metadata for an editor-only jump.
            var location = check(_runspace.SessionStateProxy.InvokeCommand);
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
