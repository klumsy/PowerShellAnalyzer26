using System.Diagnostics;
using System.Management.Automation;
using System.Management.Automation.Runspaces;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.PowerShell;

public sealed partial class PowerShellSession
{
    private long _pausedSignatureRevision;

    public Task<CommandSignatureHelp?> GetCommandSignatureHelpAsync(
        string scriptText, int cursorIndex, CancellationToken cancellationToken = default) =>
        GetCommandSignatureHelpAsync(scriptText, cursorIndex, includeDraft: false, cancellationToken);

    public Task<CommandSignatureHelp?> GetEditorCommandSignatureHelpAsync(
        string scriptText, int cursorIndex, CancellationToken cancellationToken = default) =>
        GetCommandSignatureHelpAsync(scriptText, cursorIndex, includeDraft: true, cancellationToken);

    public Task<CommandSignatureHelp?> GetEditorCommandSignatureHelpAsync(
        WorkspaceSignatureHelpRequest request, CancellationToken cancellationToken = default) =>
        GetCommandSignatureHelpAsync(request.Caller.Text, request.CaretOffset, includeDraft: true, cancellationToken, request);

    public Task<CommandSignatureHelp?> GetPausedCommandSignatureHelpAsync(
        DebugStopInfo stop, string scriptText, int cursorIndex, CancellationToken cancellationToken = default) =>
        GetPausedSignatureHelpAsync(stop, scriptText, cursorIndex, openingOnly: false, cancellationToken);

    public Task<CommandSignatureHelp?> GetMethodOpeningSignatureHelpAsync(
        string scriptText, int cursorIndex, DebugStopInfo? stop, CancellationToken cancellationToken = default) => stop is null
        ? GetCommandSignatureHelpAsync(scriptText, cursorIndex, includeDraft: false, cancellationToken, openingOnly: true)
        : GetPausedSignatureHelpAsync(stop, scriptText, cursorIndex, openingOnly: true, cancellationToken);

    public Task<CommandSignatureHelp?> GetEditorMethodOpeningSignatureHelpAsync(
        string scriptText, int cursorIndex, CancellationToken cancellationToken = default) =>
        GetCommandSignatureHelpAsync(scriptText, cursorIndex, includeDraft: true, cancellationToken, openingOnly: true);

    private async Task<CommandSignatureHelp?> GetPausedSignatureHelpAsync(
        DebugStopInfo stop, string scriptText, int cursorIndex, bool openingOnly, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(stop);
        ArgumentNullException.ThrowIfNull(scriptText);
        cancellationToken.ThrowIfCancellationRequested();

        long revision;
        lock (_debugSync)
        {
            revision = _pausedSignatureRevision;
            if (!IsCurrentLocked())
            {
                return null;
            }
        }

        var parsed = await Task.Run(() => scriptText.Length <= 32_768
            ? CommandSignatureContext.FindSignature(scriptText, cursorIndex, includeDraft: false, openingOnly: openingOnly) : default,
            cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        if (parsed.Method is { } method)
        {
            var pending = TryQueueDebuggerOperation(() => IsCurrent() ? ProjectMethodSignature(method,
                    (VariablePath path, out object? value) => TryReadStoredWatchVariable(path, frameIndex: 0, out value),
                    CommandSignatureSource.DebuggerFrame) : null,
                cancellationToken, expectedStopId: stop.StopId, onRetired: static () => null);
            var help = pending is null ? null : await pending.ConfigureAwait(false);
            return IsCurrent() ? help : null;
        }

        if (parsed.Command is not { } context)
        {
            return null;
        }

        DebuggerRequest<PausedSignatureCommand?> request;
        lock (_debugSync)
        {
            if (!IsCurrentLocked())
            {
                return null;
            }
            request = new(() => IsCurrent() ? ReadPausedSignatureCommand(context, cancellationToken) : null, cancellationToken);
            _debugCommandQueue.Enqueue(request);
        }

        try
        {
            var command = await request.Completion.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
            if (command is null || !IsCurrent())
            {
                return null;
            }
            var help = await Task.Run(() => ProjectPausedSignature(command, context, cancellationToken),
                cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            return IsCurrent() ? help : null;
        }
        catch (InvalidOperationException) when (!IsCurrent())
        {
            return null;
        }

        bool IsCurrentLocked() => !_disposed && IsCompletionStopCurrentLocked(stop) &&
            _pausedSignatureRevision == revision && _attachedStopDebugger is null && stop.ActiveFrameIndex == 0 &&
            _currentDebugStopInfo?.CallStack.FirstOrDefault() is { Index: 0, HasVerifiedLocalScope: true };

        bool IsCurrent()
        {
            lock (_debugSync)
            {
                return IsCurrentLocked();
            }
        }
    }

    private PausedSignatureCommand? ReadPausedSignatureCommand(CommandSignatureContext context, CancellationToken cancellationToken)
    {
        try
        {
            // Use the existing engine context. The runspace proxy rejects access during a pipeline.
            var command = ResolveLoadedCommand(_watchSessionState.InvokeCommand, context.InvocationName,
                cancellationToken, out _);
            return command switch
            {
                CmdletInfo cmdlet when SignatureMetadataSafety.IsBuiltInCmdlet(cmdlet) =>
                    new(cmdlet.Name, cmdlet.ModuleName, cmdlet.ImplementingType, null),
                // Definition returns source without forcing lazy ScriptBlock.Ast parsing on the stop thread.
                FunctionInfo function => new(function.Name, function.ModuleName, null, function.Definition),
                _ => null
            };
        }
        catch (RuntimeException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return null;
        }
    }

    private static CommandSignatureHelp? ProjectPausedSignature(PausedSignatureCommand command, CommandSignatureContext context,
        CancellationToken cancellationToken)
    {
        if (command.CmdletType is { } type)
        {
            // Build static engine metadata from a detached descriptor, not from the debuggee.
            var descriptor = new CmdletInfo(command.Name, type);
            return StaticCommandSignatures.Project(descriptor, context, cancellationToken) is { } help
                ? help with { Source = CommandSignatureSource.DebuggerFrame, ModuleName = command.ModuleName } : null;
        }

        // A loaded function's user attributes are never instantiated to describe it.
        return command.Definition is { Length: <= 131_072 } definition &&
            CommandSignatureContext.ParseStaticDeclaration(definition) is { } body &&
            DraftFunctionSignature.Read(body, inlineParameters: null, cancellationToken) is { } declaration
            ? StaticCommandSignatures.ProjectDeclaration(command.Name, declaration, context, command.ModuleName,
                CommandSignatureSource.DebuggerFrame) : null;
    }

    private sealed record PausedSignatureCommand(string Name, string? ModuleName, Type? CmdletType, string? Definition);

    private Task<CommandSignatureHelp?> GetCommandSignatureHelpAsync(
        string scriptText, int cursorIndex, bool includeDraft, CancellationToken cancellationToken,
        WorkspaceSignatureHelpRequest? workspace = null, bool openingOnly = false)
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

        return Task.Run(() => GetCommandSignatureHelp(scriptText, cursorIndex, includeDraft, cancellationToken, workspace, openingOnly),
            cancellationToken);
    }

    private async Task<CommandSignatureHelp?> GetCommandSignatureHelp(
        string scriptText, int cursorIndex, bool includeDraft, CancellationToken cancellationToken,
        WorkspaceSignatureHelpRequest? workspace, bool openingOnly)
    {
        var (method, context) = CommandSignatureContext.FindSignature(scriptText, cursorIndex, includeDraft,
            allowLegacyCommandFallback: true, openingOnly: openingOnly);
        cancellationToken.ThrowIfCancellationRequested();
        if (method is null && context is null)
        {
            return null;
        }

        var sibling = context is { DraftFunction: null } && workspace is not null
            ? DotSourcedSignatureHelp.Project(workspace, context, cancellationToken) : null;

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

            if (method is not null)
            {
                var overloads = ProjectMethodSignature(method, ReadLiveMethodReceiver, CommandSignatureSource.Runspace);
                cancellationToken.ThrowIfCancellationRequested();
                lock (_pipelineSync)
                {
                    return _disposed ? null : overloads;
                }
            }

            if (context is null)
            {
                return null;
            }

            // Nested and sibling draft help follow editor completion's live precedence.
            // Top-level help still describes a fresh edit of a loaded function.
            var command = ResolveLoadedCommand(_runspace.SessionStateProxy.InvokeCommand, context.InvocationName,
                cancellationToken, out var blocksDraft, preferLive: context.PrefersLiveCommand || sibling is not null);
            var help = !blocksDraft && context.DraftFunction is { } draft &&
                DraftFunctionSignature.Read(draft, cancellationToken) is { } signature
                ? StaticCommandSignatures.ProjectDraft(draft.Name, signature, context)
                : command is not null ? StaticCommandSignatures.Project(command, context, cancellationToken)
                : blocksDraft ? null : sibling?.GetCurrentHelp(cancellationToken);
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

    private bool ReadLiveMethodReceiver(VariablePath path, out object? value)
    {
        value = null;
        if (!(path.IsUnqualified || path.IsLocal || path.IsGlobal) ||
            _watchSessionState.PSVariable.Get(path.UserPath) is not { } slot || !IsStoredDebuggerVariable(slot))
        {
            return false;
        }

        value = slot.Value;
        return true;
    }

    private CommandSignatureHelp? ProjectMethodSignature(MethodSignatureContext method, MethodSignatureContext.ReadVariable read,
        CommandSignatureSource source)
    {
        var previous = Runspace.DefaultRunspace;
        try
        {
            Runspace.DefaultRunspace = _runspace;
            return method.Project(read, source);
        }
        catch (Exception error) when (error is RuntimeException or TypeLoadException or System.IO.FileLoadException or System.IO.FileNotFoundException)
        {
            return null;
        }
        finally
        {
            Runspace.DefaultRunspace = previous;
        }
    }

    private static CommandInfo? ResolveLoadedCommand(CommandInvocationIntrinsics commands, string name,
        CancellationToken cancellationToken, out bool blocksDraft, bool preferLive = false, Func<string, bool>? isDraftName = null)
    {
        blocksDraft = false;
        const CommandTypes kinds = CommandTypes.Alias | CommandTypes.Function | CommandTypes.Filter |
            CommandTypes.Cmdlet | CommandTypes.Configuration;
        var lookupKinds = preferLive ? kinds | CommandTypes.Application | CommandTypes.ExternalScript : kinds;
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        while (CommandSignatureContext.IsCommandName(name) && visited.Add(name))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (isDraftName?.Invoke(name) is true)
            {
                blocksDraft = true;
                return null;
            }
            // Exact enumeration avoids lookup hooks and module autoload. Applications
            // and external scripts can block a draft without reading their metadata.
            var command = commands.GetCommands(name, lookupKinds, nameIsPattern: false)
                .FirstOrDefault(static candidate => candidate.Visibility == SessionStateEntryVisibility.Public);
            if (command is AliasInfo alias)
            {
                // Even an unresolved or cyclic alias masks a draft.
                blocksDraft = true;
                name = alias.Definition;
            }
            else
            {
                blocksDraft |= preferLive && command is not null;
                return command is CmdletInfo or FunctionInfo && command.CommandType != CommandTypes.Configuration
                    ? command
                    : null;
            }
        }

        return null;
    }
}
