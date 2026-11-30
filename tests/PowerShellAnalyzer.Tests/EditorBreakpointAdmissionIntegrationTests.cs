using System.Management.Automation;
using System.Threading.Channels;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class EditorBreakpointAdmissionIntegrationTests
{
    [Fact]
    public async Task EditorEditsCannotMoveFromIdleToAStopOrFromOneStopToAnother()
    {
        using var deadline = CreateDeadline();
        var token = deadline.Token;
        using var runningGate = new DebuggerPauseTestGate();
        using var consoleGate = new DebuggerPauseTestGate();
        using var updateGate = new AttachedRunspaceFixture.InvocationGate();
        var directory = Directory.CreateTempSubdirectory("psa-editor-breakpoint-");
        await using var session = new PowerShellSession("editor-breakpoint-owner");
        IPowerShellSession editor = session;
        try
        {
            var path = Path.Combine(directory.FullName, "exact-breakpoint-edit.ps1");
            var source = $"{runningGate.Call}\n$reading = 41\n$reading += 1\n$reading";
            await File.WriteAllTextAsync(path, source, token);
            var initialBreakpoint = Assert.IsType<BreakpointInfo>(await editor.TryAddEditorLineBreakpointAsync(
                path, 2, expectedStopId: null, cancellationToken: token));
            var retainedBreakpoint = Assert.IsType<BreakpointInfo>(await editor.TryAddEditorLineBreakpointAsync(
                path, 4, expectedStopId: null, cancellationToken: token));
            var events = await session.ExecuteAsync(new ExecutionRequest($"& '{path}'", ExecutionKind.File, "editor-breakpoint")
            {
                SourcePath = path,
                ExpectedSavedFileText = source
            }, token);
            await runningGate.Entered.WaitAsync(token);
            Assert.Null(await editor.TryAddEditorLineBreakpointAsync(path, 3, expectedStopId: null, cancellationToken: token));
            Assert.False(await editor.TryRemoveEditorLineBreakpointAsync(retainedBreakpoint.Id, expectedStopId: null, token));
            runningGate.Release();

            var first = (await ReadUntilAsync<DebuggerStoppedEvent>(events, token)).StopInfo;
            Assert.False(first.IsAttachedRunspace);
            Assert.Equal(2, first.Line);
            Assert.Equal(initialBreakpoint.Id, Assert.Single(first.Breakpoints).Id);
            var console = editor.ExecuteDebuggerCommandAsync(consoleGate.Call, first.ActiveFrameIndex, token);
            await consoleGate.Entered.WaitAsync(token);
            var queuedAdd = editor.TryAddEditorLineBreakpointAsync(path, 3, first.StopId, cancellationToken: token);
            var queuedRemove = editor.TryRemoveEditorLineBreakpointAsync(retainedBreakpoint.Id, first.StopId, token);
            Assert.False(queuedAdd.IsCompleted);
            Assert.False(queuedRemove.IsCompleted);
            Assert.True(await editor.TryResumeDebuggerAsync(DebugResumeActionKind.StepOver, first.StopId, token));
            consoleGate.Release();
            await console;
            Assert.Null(await queuedAdd);
            Assert.False(await queuedRemove);

            var second = (await ReadUntilAsync<DebuggerStoppedEvent>(events, token)).StopInfo;
            Assert.Equal(3, second.Line);
            Assert.True(second.StopId > first.StopId);
            Assert.Null(await editor.TryAddEditorLineBreakpointAsync(path, 3, first.StopId, cancellationToken: token));
            Assert.False(await editor.TryRemoveEditorLineBreakpointAsync(retainedBreakpoint.Id, first.StopId, token));
            Assert.Null(await editor.TryAddEditorLineBreakpointAsync(path, 3, expectedStopId: null, cancellationToken: token));
            Assert.False(await editor.TryRemoveEditorLineBreakpointAsync(retainedBreakpoint.Id, expectedStopId: null, token));
            Assert.Equal(new[] { initialBreakpoint.Id, retainedBreakpoint.Id },
                session.NativeRunspace.Debugger.GetBreakpoints().Select(item => item.Id));

            Assert.True(await editor.TryRemoveEditorLineBreakpointAsync(retainedBreakpoint.Id, second.StopId, token));
            var debugger = session.NativeRunspace.Debugger;
            BreakpointInfo current;
            debugger.BreakpointUpdated += HoldNativeSet;
            try
            {
                var admitted = editor.TryAddEditorLineBreakpointAsync(path, 4, second.StopId, cancellationToken: token);
                await updateGate.WaitForEntryAsync(token);
                // The native notification is synchronous, but must not hold the stop lock.
                var resume = Task.Run(() => editor.TryResumeDebuggerAsync(DebugResumeActionKind.Continue, second.StopId, token), token);
                Assert.True(await resume.WaitAsync(token));
                Assert.False(admitted.IsCompleted);
                updateGate.Release();
                current = Assert.IsType<BreakpointInfo>(await admitted);
            }
            finally
            {
                updateGate.Release();
                debugger.BreakpointUpdated -= HoldNativeSet;
            }

            var third = (await ReadUntilAsync<DebuggerStoppedEvent>(events, token)).StopInfo;
            Assert.Equal(current.Id, Assert.Single(third.Breakpoints).Id);
            Assert.True(await editor.TryRemoveEditorLineBreakpointAsync(current.Id, third.StopId, token));
            Assert.True(await editor.TryResumeDebuggerAsync(DebugResumeActionKind.Continue, third.StopId, token));
            Assert.Empty((await ReadUntilAsync<ExecutionCompletedEvent>(events, token)).Summary.Errors);
            _ = await editor.GetPromptTextAsync(token);

            Assert.Null(await editor.TryAddEditorLineBreakpointAsync(path, 3, third.StopId, cancellationToken: token));
            Assert.False(await editor.TryRemoveEditorLineBreakpointAsync(initialBreakpoint.Id, third.StopId, token));
            Assert.True(await editor.TryRemoveEditorLineBreakpointAsync(initialBreakpoint.Id, expectedStopId: null, token));
            Assert.Empty(session.NativeRunspace.Debugger.GetBreakpoints());
        }
        finally
        {
            runningGate.Release();
            consoleGate.Release();
            await session.StopAsync().WaitAsync(TimeSpan.FromSeconds(5));
            directory.Delete(recursive: true);
        }

        void HoldNativeSet(object? sender, BreakpointUpdatedEventArgs args)
        {
            if (args.UpdateType == BreakpointUpdateType.Set)
            {
                updateGate.Enter();
            }
        }
    }

    [Fact]
    public async Task IdleEditReservationKeepsExecutionOutUntilTheNativeUpdateReturns()
    {
        using var deadline = CreateDeadline();
        var token = deadline.Token;
        using var updateGate = new AttachedRunspaceFixture.InvocationGate();
        var directory = Directory.CreateTempSubdirectory("psa-idle-breakpoint-admission-");
        await using var session = new PowerShellSession("idle-editor-breakpoint");
        var debugger = session.NativeRunspace.Debugger;
        debugger.BreakpointUpdated += HoldNativeSet;
        try
        {
            var path = Path.Combine(directory.FullName, "idle-edit.ps1");
            const string source = "'start'\n'end'";
            await File.WriteAllTextAsync(path, source, token);
            var edit = session.TryAddEditorLineBreakpointAsync(path, 2, expectedStopId: null, cancellationToken: token);
            await updateGate.WaitForEntryAsync(token);
            var execution = session.ExecuteAsync(new ExecutionRequest($"& '{path}'", ExecutionKind.File, "idle-edit")
            {
                SourcePath = path,
                ExpectedSavedFileText = source
            }, token);
            Assert.False(execution.IsCompleted);
            Assert.False(edit.IsCompleted);
            updateGate.Release();

            var breakpoint = Assert.IsType<BreakpointInfo>(await edit);
            var events = await execution;
            var stop = (await ReadUntilAsync<DebuggerStoppedEvent>(events, token)).StopInfo;
            Assert.Equal(breakpoint.Id, Assert.Single(stop.Breakpoints).Id);
            Assert.True(await session.TryResumeDebuggerAsync(DebugResumeActionKind.Continue, stop.StopId, token));
            Assert.Empty((await ReadUntilAsync<ExecutionCompletedEvent>(events, token)).Summary.Errors);
        }
        finally
        {
            updateGate.Release();
            debugger.BreakpointUpdated -= HoldNativeSet;
            await session.StopAsync().WaitAsync(TimeSpan.FromSeconds(5));
            directory.Delete(recursive: true);
        }

        void HoldNativeSet(object? sender, BreakpointUpdatedEventArgs args)
        {
            if (args.UpdateType == BreakpointUpdateType.Set)
            {
                updateGate.Enter();
            }
        }
    }

    [Fact]
    public async Task AttachedEditorEditsTouchNeitherControllerNorChildAndLeaveExactDetachAvailable()
    {
        using var deadline = CreateDeadline();
        var token = deadline.Token;
        using var child = new AttachedRunspaceFixture();
        await using var session = new PowerShellSession("editor-breakpoint-controller");
        IPowerShellSession editor = session;
        var retained = Assert.IsType<BreakpointInfo>(await editor.TryAddEditorLineBreakpointAsync(
            child.ScriptPath, 6, expectedStopId: null, cancellationToken: token));
        try
        {
            await child.AttachGate.WaitForEntryAsync(token);
            var events = await session.ExecuteAsync(new ExecutionRequest(child.AttachCommand), token);
            await child.WaitForAttachAsync(token);
            child.AttachGate.Release();
            var stop = (await ReadUntilAsync<DebuggerStoppedEvent>(events, token)).StopInfo;
            Assert.True(stop.IsAttachedRunspace);

            Assert.Null(await editor.TryAddEditorLineBreakpointAsync(child.ScriptPath, 7, stop.StopId, cancellationToken: token));
            Assert.False(await editor.TryRemoveEditorLineBreakpointAsync(retained.Id, stop.StopId, token));
            Assert.Null(await editor.TryAddEditorLineBreakpointAsync(child.ScriptPath, 7, expectedStopId: null, cancellationToken: token));
            Assert.False(await editor.TryRemoveEditorLineBreakpointAsync(retained.Id, expectedStopId: null, token));
            Assert.Equal(retained.Id, Assert.Single(session.NativeRunspace.Debugger.GetBreakpoints()).Id);
            Assert.Equal(0, child.NativeBreakpointCount);

            Assert.True(await editor.TryDetachDebuggerAsync(stop, token));
            await ReadUntilAsync<ExecutionCompletedEvent>(events, token);
            await child.TailGate.WaitForEntryAsync(token);
            Assert.False(child.IsAttached);
            child.TailGate.Release();
            await child.Invocation.WaitAsync(token);
            Assert.Equal("child-tail", Assert.Single(child.Output).BaseObject);
        }
        finally
        {
            child.ReleaseGates();
            await session.StopAsync().WaitAsync(TimeSpan.FromSeconds(5));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task IdleEditMayWaitForPromptWorkButCannotCrossScriptAdmission(bool startScript)
    {
        using var deadline = CreateDeadline();
        var token = deadline.Token;
        using var promptGate = new DebuggerPauseTestGate();
        using var scriptGate = new DebuggerPauseTestGate();
        await using var session = new PowerShellSession("editor-breakpoint-idle-epoch");
        try
        {
            var setup = await session.ExecuteAsync(
                new ExecutionRequest($"function global:prompt {{ {promptGate.Call}; 'test> ' }}"), token);
            Assert.Empty((await ReadUntilAsync<ExecutionCompletedEvent>(setup, token)).Summary.Errors);
            var prompt = session.GetPromptTextAsync(token);
            await promptGate.Entered.WaitAsync(token);

            var path = Path.Combine(Path.GetTempPath(), "editor-prompt-wait.ps1");
            var edit = session.TryAddEditorLineBreakpointAsync(path, 1, expectedStopId: null, cancellationToken: token);
            Assert.False(edit.IsCompleted);
            if (!startScript)
            {
                promptGate.Release();
                await prompt;
                Assert.NotNull(await edit);
                return;
            }

            var pendingScript = session.ExecuteAsync(new ExecutionRequest(scriptGate.Call), token);
            Assert.False(pendingScript.IsCompleted);
            // No active pipeline has been published yet, but its admission already rejects edits.
            Assert.Null(await session.TryAddEditorLineBreakpointAsync(path, 2, expectedStopId: null, cancellationToken: token));
            promptGate.Release();
            await prompt;
            var events = await pendingScript;
            await scriptGate.Entered.WaitAsync(token);
            scriptGate.Release();
            Assert.Empty((await ReadUntilAsync<ExecutionCompletedEvent>(events, token)).Summary.Errors);
            Assert.Null(await edit);
            Assert.Empty(session.NativeRunspace.Debugger.GetBreakpoints());
        }
        finally
        {
            promptGate.Release();
            scriptGate.Release();
            await session.StopAsync().WaitAsync(TimeSpan.FromSeconds(5));
        }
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
