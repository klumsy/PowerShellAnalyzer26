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
            var source = workspace is null ? scriptText : PowerShellScriptParseService.MaskWorkspaceModulePreamble(scriptText);
            if (BufferDefinitionResolver.Resolve(source, caretOffset, workspace, cancellationToken) is not { } location)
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

    public Task<WorkspaceScriptDefinitionLocation?> GetWorkspaceScriptDefinitionAsync(
        WorkspaceCompletionRequest request, CancellationToken cancellationToken = default) =>
        Task.Run(async () =>
        {
            var relative = await CaptureWorkspaceScriptDirectoryAsync(request.Caller.Text, cancellationToken).ConfigureAwait(false);
            return WorkspaceScriptInvocation.Definition(request, cancellationToken, relative) is { } projection &&
                await ConfirmDefinitionAsync(commands => CanUseWorkspaceScript(commands, projection.InvocationPath, projection.Directory)
                    ? projection.Location : null, cancellationToken).ConfigureAwait(false) is { } location &&
                await location.DiskWitness.IsCurrentAsync(cancellationToken).ConfigureAwait(false) ? location : null;
        }, cancellationToken);

    private WorkspaceScriptInvocation.RelativeContext ReadWorkspaceScriptDirectory() =>
        new(ReadRequirementDirectory(), ConfirmWorkspaceScriptDirectoryAsync);

    private Task<WorkspaceScriptInvocation.RelativeContext?> CaptureWorkspaceScriptDirectoryAsync(string text, CancellationToken token) =>
        WorkspaceScriptInvocation.MightCallScript(text) && WorkspaceRelativePath.MightAppear(text)
            ? ConfirmDefinitionAsync(_ => ReadWorkspaceScriptDirectory(), token)
            : Task.FromResult<WorkspaceScriptInvocation.RelativeContext?>(null);

    private async Task<bool> ConfirmWorkspaceScriptDirectoryAsync(string invocation, string directory, CancellationToken token) =>
        await ConfirmDefinitionAsync(commands => CanUseWorkspaceScript(commands, invocation, directory) ? directory : null,
            token).ConfigureAwait(false) is not null;

    private bool CanUseWorkspaceScript(CommandInvocationIntrinsics commands, string invocation, string? directory) =>
        (directory is null || string.Equals(directory, ReadRequirementDirectory(),
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)) &&
        !HasWorkspaceScriptOverride(commands, invocation);

    private static bool HasWorkspaceScriptOverride(CommandInvocationIntrinsics commands, string path) =>
        commands.GetCommands(path, CommandTypes.Alias | CommandTypes.Function | CommandTypes.Filter, nameIsPattern: false)
            .Any(IsPublicCommand);

    public Task<LoadedDefinitionLocation?> GetLoadedDefinitionAsync(
        string scriptText, int caretOffset, CancellationToken cancellationToken = default) =>
        Task.Run(async () =>
        {
            var text = PowerShellScriptParseService.MaskWorkspaceModulePreamble(scriptText);
            if (LoadedCommandDefinition.FindCall(text, caretOffset, cancellationToken) is not { } call)
            {
                return null;
            }

            var source = await ConfirmDefinitionAsync(commands =>
                ResolveLoadedCommand(commands, call.Name, cancellationToken, out _, isDraftName: call.MayBeShadowed)
                    is FunctionInfo function ? LoadedCommandDefinition.Capture(function) : null,
                cancellationToken).ConfigureAwait(false);
            return source?.Verify(cancellationToken);
        }, cancellationToken);

    private async Task<DotSourcedDefinitionLocation?> FindDotSourcedDefinition(
        DotSourcedDefinitionRequest request, CancellationToken cancellationToken)
    {
        if (DotSourcedDefinitionResolver.ProjectDefinition(request, cancellationToken) is not { } projection)
        {
            return null;
        }

        var bound = await ConfirmDefinitionAsync(commands =>
        {
            const CommandTypes kinds = CommandTypes.Alias | CommandTypes.Function | CommandTypes.Filter |
                CommandTypes.Cmdlet | CommandTypes.Configuration;
            return commands.GetCommands(projection.Location.Name, kinds, nameIsPattern: false).Any(IsPublicCommand) ||
                !ConfirmDotSourcedLoaders(commands, projection.Graph, cancellationToken) ? null : projection;
        }, cancellationToken).ConfigureAwait(false);
        if (bound?.GetCurrentLocation(cancellationToken) is not { } location) return null;
        return bound.Graph.NativeBindings is null ? location : location with
        {
            DiskWitness = WitnessDotSourcedLoaders(bound.Graph, location.Name)
        };
    }

    private bool ConfirmDotSourcedLoaders(CommandInvocationIntrinsics commands, DotSourcedDefinitionResolver.HelperGraph graph,
        CancellationToken token) => graph.NativeBindings is not { } bindings ||
        ConfirmNativeWorkspaceModuleCommands(commands, bindings, token) &&
        graph.Sources.All(source => !HasWorkspaceScriptOverride(commands, source.Path));

    private IDefinitionDiskWitness WitnessDotSourcedLoaders(DotSourcedDefinitionResolver.HelperGraph graph, string name)
    {
        var files = DotSourcedDefinitionResolver.CreateWitness(graph);
        return graph.NativeBindings is null ? files : new OutputTypeWitness(files, async token =>
            await ConfirmDefinitionAsync(commands => !HasEditorCompletionCommand(commands, name) &&
                ConfirmDotSourcedLoaders(commands, graph, token) ? name : null, token).ConfigureAwait(false) is not null);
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

            // Inspect already-loaded entries only. Do not run lookup hooks, probe
            // PATH, discover modules, or read script files under this gate.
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
