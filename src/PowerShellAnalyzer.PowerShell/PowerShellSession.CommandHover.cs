using System.Management.Automation;
using System.Management.Automation.Language;
using System.Management.Automation.Runspaces;

namespace PowerShellAnalyzer.PowerShell;

public sealed partial class PowerShellSession
{
    public Task<string?> GetEditorCommandSynopsisAsync(
        string scriptText, int hoverOffset, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(scriptText);
        return Task.Run(() => GetEditorCommandSynopsis(scriptText, hoverOffset, cancellationToken), cancellationToken);
    }

    private string? GetEditorCommandSynopsis(string source, int offset, CancellationToken cancellationToken)
    {
        if ((uint)offset >= (uint)source.Length ||
            CommandSignatureContext.ParseWithoutDiscovery(source) is not { } script)
        {
            return null;
        }

        // Unlike F1, only the command element owns this tooltip, not the enclosing invocation.
        var commandToken = script.Find(node => node is CommandAst command &&
            command.CommandElements[0] is StringConstantExpressionAst name &&
            name.Extent.StartOffset <= offset && offset < name.Extent.EndOffset &&
            CommandSignatureContext.IsCommandName(name.Value), searchNestedScriptBlocks: true) as CommandAst;
        cancellationToken.ThrowIfCancellationRequested();
        if (commandToken?.GetCommandName() is not { } invocationName)
        {
            return null;
        }

        try
        {
            // Read the detached help metadata after releasing the runspace for execution.
            var synopsis = CaptureCommandSynopsis(invocationName, cancellationToken)?.Read(cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            lock (_pipelineSync)
            {
                return _disposed || _activePowerShell is not null ? null : synopsis;
            }
        }
        catch (RuntimeException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return null;
        }
    }

    private LocalCommandSynopsis? CaptureCommandSynopsis(string invocationName, CancellationToken cancellationToken)
    {
        lock (_pipelineSync)
        {
            // A passive request must not queue behind a pipeline or a stopped debugger.
            if (_disposed || _activePowerShell is not null || !_executionGate.Wait(0, cancellationToken))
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

            var command = ResolveLoadedCommand(_runspace.SessionStateProxy.InvokeCommand, invocationName,
                cancellationToken, out _);
            return LocalCommandSynopsis.Capture(command);
        }
        finally
        {
            _executionGate.Release();
        }
    }
}
