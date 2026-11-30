using System.Diagnostics;
using System.Management.Automation;
using System.Management.Automation.Runspaces;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.PowerShell;

public sealed partial class PowerShellSession
{
    public Task<CommandSignatureHelp?> GetCommandSignatureHelpAsync(
        string scriptText, int cursorIndex, CancellationToken cancellationToken = default) =>
        GetCommandSignatureHelpAsync(scriptText, cursorIndex, includeDraft: false, cancellationToken);

    public Task<CommandSignatureHelp?> GetEditorCommandSignatureHelpAsync(
        string scriptText, int cursorIndex, CancellationToken cancellationToken = default) =>
        GetCommandSignatureHelpAsync(scriptText, cursorIndex, includeDraft: true, cancellationToken);

    private Task<CommandSignatureHelp?> GetCommandSignatureHelpAsync(
        string scriptText, int cursorIndex, bool includeDraft, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scriptText);
        cancellationToken.ThrowIfCancellationRequested();

        lock (_pipelineSync)
        {
            if (_disposed || _activePowerShell is not null)
            {
                return Task.FromResult<CommandSignatureHelp?>(null);
            }
        }

        return Task.Run(() => GetCommandSignatureHelp(scriptText, cursorIndex, includeDraft, cancellationToken), cancellationToken);
    }

    private async Task<CommandSignatureHelp?> GetCommandSignatureHelp(
        string scriptText, int cursorIndex, bool includeDraft, CancellationToken cancellationToken)
    {
        var context = CommandSignatureContext.Find(scriptText, cursorIndex, includeDraft);
        cancellationToken.ThrowIfCancellationRequested();
        if (context is null)
        {
            return null;
        }

        var handoff = Stopwatch.StartNew();
        while (true)
        {
            lock (_pipelineSync)
            {
                // Dispose marks the session before waiting on the gate. A running or
                // debug-stopped execution never participates in the background handoff.
                if (_disposed || _activePowerShell is not null)
                {
                    return null;
                }

                if (_executionGate.Wait(0, cancellationToken))
                {
                    break;
                }
            }

            var remaining = TimeSpan.FromMilliseconds(100) - handoff.Elapsed;
            if (remaining <= TimeSpan.Zero)
            {
                return null;
            }

            await Task.Delay(remaining < TimeSpan.FromMilliseconds(10) ? remaining : TimeSpan.FromMilliseconds(10),
                cancellationToken).ConfigureAwait(false);
        }

        try
        {
            if (_runspace.RunspaceAvailability != RunspaceAvailability.Available)
            {
                return null;
            }

            // An unresolved or cyclic live alias still masks a same-name draft declaration.
            var command = ResolveSignatureCommand(context.InvocationName, cancellationToken, out var isAlias);
            var help = !isAlias && context.DraftFunction is { } draft &&
                DraftFunctionSignature.TryRead(draft, cancellationToken, out var parameters)
                ? StaticCommandSignatures.ProjectDraft(draft.Name, parameters, context)
                : command is null ? null : StaticCommandSignatures.Project(command, context, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            lock (_pipelineSync)
            {
                return _disposed ? null : help;
            }
        }
        catch (RuntimeException)
        {
            // An incomplete or invalid declaration need not interrupt editing.
            cancellationToken.ThrowIfCancellationRequested();
            return null;
        }
        finally
        {
            _executionGate.Release();
        }
    }

    private CommandInfo? ResolveSignatureCommand(string name, CancellationToken cancellationToken, out bool isAlias)
    {
        isAlias = false;
        const CommandTypes kinds = CommandTypes.Alias | CommandTypes.Function | CommandTypes.Filter |
            CommandTypes.Cmdlet | CommandTypes.Configuration;
        var commands = _runspace.SessionStateProxy.InvokeCommand;
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        while (CommandSignatureContext.IsCommandName(name) && visited.Add(name))
        {
            cancellationToken.ThrowIfCancellationRequested();
            // Exact, loaded-only lookup, including for aliases. ReferencedCommand can fall
            // back to the full discovery path (including hooks and module autoload).
            var command = commands.GetCommands(name, kinds, nameIsPattern: false)
                .FirstOrDefault(static candidate => candidate.Visibility == SessionStateEntryVisibility.Public);
            if (command is AliasInfo alias)
            {
                isAlias = true;
                name = alias.Definition;
            }
            else
            {
                return command is CmdletInfo or FunctionInfo && command.CommandType != CommandTypes.Configuration
                    ? command
                    : null;
            }
        }

        return null;
    }
}
