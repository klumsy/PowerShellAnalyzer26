using System.Threading.Channels;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class BreakpointManagerMutationIntegrationTests
{
    [Fact]
    public async Task AStepRetiresQueuedManagerChangesAndTheNextStopCanEditConsoleAndWorkspaceBreakpoints()
    {
        using var deadline = CreateDeadline();
        var token = deadline.Token;
        using var consoleGate = new DebuggerPauseTestGate();
        var directory = Directory.CreateTempSubdirectory("psa-manager-edit-");
        await using var session = new PowerShellSession("manager-edit-owner");
        IPowerShellSession owner = session;
        try
        {
            var setup = await owner.ExecuteAsync(new ExecutionRequest(
                "$null = Set-PSBreakpoint -Command 'Write-ConsoleOnlyProbe' -Action {}"), token);
            Assert.Empty((await ReadUntilAsync<ExecutionCompletedEvent>(setup, token)).Summary.Errors);
            var external = Assert.Single(owner.GetBreakpointSnapshot());
            Assert.True(external.HasCustomAction);
            Assert.False(external.IsWorkspaceOwned);
            var original = session.NativeRunspace.Debugger.GetBreakpoint(external.Id);

            var path = Path.Combine(directory.FullName, "manager-edit.ps1");
            const string source = "$reading = 41\n$reading += 1\n$reading";
            await File.WriteAllTextAsync(path, source, token);
            var entry = await owner.AddLineBreakpointAsync(path, 1, token);
            var future = await owner.AddLineBreakpointAsync(path, 3, token);
            var events = await owner.ExecuteAsync(new ExecutionRequest($"& '{path}'", ExecutionKind.File)
            {
                SourcePath = path,
                ExpectedSavedFileText = source
            }, token);
            var first = (await ReadUntilAsync<DebuggerStoppedEvent>(events, token)).StopInfo;
            Assert.Equal(entry.Id, Assert.Single(first.Breakpoints).Id);
            var firstContext = Assert.IsAssignableFrom<BreakpointEditContext>(owner.CaptureBreakpointEditContext(first.StopId));

            var console = owner.ExecuteDebuggerCommandAsync(consoleGate.Call, first.ActiveFrameIndex, token);
            await consoleGate.Entered.WaitAsync(token);
            var disable = owner.TrySetBreakpointEnabledAsync(future.Id, false, firstContext, token);
            var remove = owner.TryRemoveBreakpointAsync(external.Id, firstContext, token);
            var batch = owner.TryChangeBreakpointsAsync([external, future], BreakpointBatchChange.Remove, firstContext, token);
            var add = owner.TryAddNamedBreakpointAsync(BreakpointKind.Variable, "$other",
                VariableBreakpointAccess.Read, path, firstContext, token);
            Assert.False(disable.IsCompleted);
            Assert.False(remove.IsCompleted);
            Assert.False(batch.IsCompleted);
            Assert.False(add.IsCompleted);
            Assert.True(await owner.TryResumeDebuggerAsync(DebugResumeActionKind.StepOver, first.StopId, token));
            consoleGate.Release();
            await console;
            Assert.False(await disable);
            Assert.False(await remove);
            Assert.Null(await batch);
            Assert.Null(await add);

            var second = (await ReadUntilAsync<DebuggerStoppedEvent>(events, token)).StopInfo;
            Assert.Equal(2, second.Line);
            Assert.True(second.StopId > first.StopId);
            Assert.False(await owner.TrySetBreakpointEnabledAsync(future.Id, false, firstContext, token));
            Assert.False(await owner.TryRemoveBreakpointAsync(external.Id, firstContext, token));
            Assert.Equal(3, owner.GetBreakpointSnapshot().Count);
            Assert.True(session.NativeRunspace.Debugger.GetBreakpoint(future.Id).Enabled);
            Assert.Same(original, session.NativeRunspace.Debugger.GetBreakpoint(external.Id));

            var current = Assert.IsAssignableFrom<BreakpointEditContext>(owner.CaptureBreakpointEditContext(second.StopId));
            var batchSelection = owner.GetBreakpointSnapshot().Where(point => point.Id == external.Id || point.Id == future.Id).ToArray();
            Assert.Equal(new(2, 0, 0), await owner.TryChangeBreakpointsAsync(batchSelection, BreakpointBatchChange.Disable, current, token));
            Assert.Same(original, session.NativeRunspace.Debugger.GetBreakpoint(external.Id));
            var disabled = Assert.Single(owner.GetBreakpointSnapshot(), item => item.Id == external.Id);
            Assert.False(disabled.Enabled);
            Assert.True(disabled.HasCustomAction);
            Assert.False(disabled.IsWorkspaceOwned);
            Assert.True(await owner.TryRemoveBreakpointAsync(external.Id, current, token));
            Assert.True(await owner.TrySetBreakpointEnabledAsync(future.Id, false, current, token));
            var named = Assert.IsType<BreakpointInfo>(await owner.TryAddNamedBreakpointAsync(BreakpointKind.Variable, "$other",
                VariableBreakpointAccess.Read, path, current, token));
            Assert.Equal((BreakpointKind.Variable, "other", VariableBreakpointAccess.Read, path),
                (named.Kind, named.Target, named.Access, named.Path));
            Assert.True(named.IsWorkspaceOwned);

            Assert.True(await owner.TryResumeDebuggerAsync(DebugResumeActionKind.Continue, second.StopId, token));
            var completed = await ReadUntilAsync<ExecutionCompletedEvent>(events, token);
            Assert.Empty(completed.Summary.Errors);
            Assert.Equal(42, Assert.Single(completed.Summary.OutputObjects));
            _ = await owner.GetPromptTextAsync(token);
            Assert.False(await owner.TryRemoveBreakpointAsync(future.Id, current, token));
            var idle = Assert.IsAssignableFrom<BreakpointEditContext>(owner.CaptureBreakpointEditContext(null));
            Assert.True(await owner.TrySetBreakpointEnabledAsync(future.Id, true, idle, token));
            Assert.True(await owner.TryRemoveBreakpointAsync(named.Id, idle, token));
            Assert.True(session.NativeRunspace.Debugger.GetBreakpoint(future.Id).Enabled);
            Assert.Null(session.NativeRunspace.Debugger.GetBreakpoint(named.Id));
        }
        finally
        {
            consoleGate.Release();
            await owner.StopAsync().WaitAsync(TimeSpan.FromSeconds(5));
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task BatchPreflightsEveryDefinitionAndLimitsChangesToTheExactSelection()
    {
        using var deadline = CreateDeadline();
        var token = deadline.Token;
        await using var session = new PowerShellSession("manager-batch-owner");
        await using var peer = new PowerShellSession("manager-batch-peer");
        var context = Assert.IsAssignableFrom<BreakpointEditContext>(session.CaptureBreakpointEditContext(null));
        var path = Path.Combine(Path.GetTempPath(), "manager-batch.ps1");
        var line = await session.AddLineBreakpointAsync(path, 1, token, deferBinding: true);
        var command = Assert.IsType<BreakpointInfo>(await session.TryAddNamedBreakpointAsync(BreakpointKind.Command,
            "Get-PsaBatch", VariableBreakpointAccess.Write, null, context, token));
        var variable = Assert.IsType<BreakpointInfo>(await session.TryAddNamedBreakpointAsync(BreakpointKind.Variable,
            "psaBatch", VariableBreakpointAccess.Write, null, context, token));
        var originalCommand = session.NativeRunspace.Debugger.GetBreakpoint(command.Id);

        Assert.True(await session.TrySetBreakpointEnabledAsync(command.Id, false, context, token));
        Assert.Null(await session.TryChangeBreakpointsAsync([line, command], BreakpointBatchChange.Remove, context, token));
        Assert.Null(await session.TryChangeBreakpointsAsync([line, line], BreakpointBatchChange.Remove, context, token));
        Assert.Null(await peer.TryChangeBreakpointsAsync([line], BreakpointBatchChange.Remove, context, token));
        Assert.Equal(3, session.GetBreakpointSnapshot().Count);

        var selected = session.GetBreakpointSnapshot().Where(point => point.Id != variable.Id).ToArray();
        Assert.Equal(new(1, 1, 0), await session.TryChangeBreakpointsAsync(selected, BreakpointBatchChange.Disable, context, token));
        Assert.Same(originalCommand, session.NativeRunspace.Debugger.GetBreakpoint(command.Id));
        Assert.True(session.NativeRunspace.Debugger.GetBreakpoint(variable.Id).Enabled);
        selected = session.GetBreakpointSnapshot().Where(point => point.Id != variable.Id).ToArray();
        Assert.Equal(new(2, 0, 0), await session.TryChangeBreakpointsAsync(selected, BreakpointBatchChange.Remove, context, token));
        Assert.Equal(variable, Assert.Single(session.GetBreakpointSnapshot()));
    }

    [Fact]
    public async Task RebindRejectsARetiredIdleContextAndPreservesTheDefinitionOnASuccessfulRetry()
    {
        using var deadline = CreateDeadline();
        var token = deadline.Token;
        await using var session = new PowerShellSession("manager-rebind-owner");
        var path = Path.Combine(Path.GetTempPath(), "manager-rebind.ps1");
        var point = await session.AddLineBreakpointAsync(path, 1, token, deferBinding: true);
        var stale = Assert.IsAssignableFrom<BreakpointEditContext>(session.CaptureBreakpointEditContext(null));
        Assert.True(await session.TrySetLineBreakpointPolicyAsync(point.Id, "$true", null, stale, token));
        Assert.True(await session.TrySetBreakpointEnabledAsync(point.Id, false, stale, token));
        var original = session.NativeRunspace.Debugger.GetBreakpoint(point.Id);

        var events = await session.ExecuteAsync(new ExecutionRequest("'intervening execution'"), token);
        Assert.Empty((await ReadUntilAsync<ExecutionCompletedEvent>(events, token)).Summary.Errors);
        _ = await session.GetPromptTextAsync(token);
        Assert.False(await session.TryRebindWorkspaceLineBreakpointAsync(point.Id, path, 3, stale, token));
        Assert.Same(original, session.NativeRunspace.Debugger.GetBreakpoint(point.Id));
        Assert.True(Assert.Single(session.GetBreakpointSnapshot()).IsBindingSuppressed);

        var current = Assert.IsAssignableFrom<BreakpointEditContext>(session.CaptureBreakpointEditContext(null));
        Assert.True(await session.TryRebindWorkspaceLineBreakpointAsync(point.Id, path, 3, current, token));
        var rebound = Assert.Single(session.GetBreakpointSnapshot());
        Assert.Equal((point.Id, 3, "$true", false, false),
            (rebound.Id, rebound.Line, rebound.Condition, rebound.Enabled, rebound.IsBindingSuppressed));
        Assert.False(session.NativeRunspace.Debugger.GetBreakpoint(point.Id).Enabled);
    }

    private static CancellationTokenSource CreateDeadline()
    {
        var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        return timeout;
    }

    private static async Task<T> ReadUntilAsync<T>(ChannelReader<SessionEvent> events, CancellationToken token) where T : SessionEvent
    {
        await foreach (var item in events.ReadAllAsync(token))
        {
            if (item is T match)
            {
                return match;
            }
            Assert.False(item is DebuggerStoppedEvent or ExecutionCompletedEvent, $"Unexpected {item.GetType().Name} awaiting {typeof(T).Name}.");
        }
        throw new InvalidOperationException($"Execution completed before {typeof(T).Name}.");
    }
}
