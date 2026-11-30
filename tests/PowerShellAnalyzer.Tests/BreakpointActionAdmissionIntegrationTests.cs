using System.Threading.Channels;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class BreakpointActionAdmissionIntegrationTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OnlyTheCapturedLocalStopOrUnchangedIdleContextCanChangeAnAction(bool tracepoint)
    {
        using var timeout = CreateDeadline();
        var token = timeout.Token;
        using var consoleGate = new DebuggerPauseTestGate();
        var directory = Directory.CreateTempSubdirectory("psa-breakpoint-action-admission-");
        await using var session = new PowerShellSession("action-owner");
        IPowerShellSession owner = session;
        try
        {
            var path = Path.Combine(directory.FullName, "action.ps1");
            const string source = "$reading = 41\n$reading += 1\n$reading\n";
            await File.WriteAllTextAsync(path, source, token);
            var entry = await owner.AddLineBreakpointAsync(path, 1, token);
            var target = await owner.AddLineBreakpointAsync(path, 3, token);
            var nativeTarget = session.NativeRunspace.Debugger.GetBreakpoint(target.Id);
            var idle = Assert.IsAssignableFrom<BreakpointEditContext>(owner.CaptureBreakpointEditContext(null));
            Assert.True(await ApplyAsync(idle, clear: true));

            var events = await owner.ExecuteAsync(new ExecutionRequest($"& '{path}'", ExecutionKind.File)
            {
                SourcePath = path,
                ExpectedSavedFileText = source
            }, token);
            var first = (await ReadUntilAsync<DebuggerStoppedEvent>(events, token)).StopInfo;
            Assert.Equal(entry.Id, Assert.Single(first.Breakpoints).Id);
            var firstContext = Assert.IsAssignableFrom<BreakpointEditContext>(owner.CaptureBreakpointEditContext(first.StopId));
            Assert.Null(owner.CaptureBreakpointEditContext(null));
            Assert.False(await ApplyAsync(idle));

            var console = owner.ExecuteDebuggerCommandAsync(consoleGate.Call, first.ActiveFrameIndex, token);
            await consoleGate.Entered.WaitAsync(token);
            var queued = ApplyAsync(firstContext);
            Assert.False(queued.IsCompleted);
            Assert.True(await owner.TryResumeDebuggerAsync(DebugResumeActionKind.StepOver, first.StopId, token));
            consoleGate.Release();
            await console;
            Assert.False(await queued);

            var second = (await ReadUntilAsync<DebuggerStoppedEvent>(events, token)).StopInfo;
            Assert.Equal(2, second.Line);
            Assert.True(second.StopId > first.StopId);
            Assert.False(await ApplyAsync(firstContext));
            Assert.Same(nativeTarget, session.NativeRunspace.Debugger.GetBreakpoint(target.Id));
            var secondContext = Assert.IsAssignableFrom<BreakpointEditContext>(owner.CaptureBreakpointEditContext(second.StopId));
            Assert.True(await ApplyAsync(secondContext));
            Assert.False(await ApplyAsync(firstContext, clear: true));
            Assert.True(await owner.TryResumeDebuggerAsync(DebugResumeActionKind.Continue, second.StopId, token));

            if (tracepoint)
            {
                var hit = (await ReadUntilAsync<TracepointHitEvent>(events, token)).Hit;
                Assert.Equal(target.Id, hit.BreakpointId);
                Assert.Equal("captured", hit.Message);
            }
            else
            {
                var third = (await ReadUntilAsync<DebuggerStoppedEvent>(events, token)).StopInfo;
                Assert.Equal(target.Id, Assert.Single(third.Breakpoints).Id);
                Assert.True(await owner.TryResumeDebuggerAsync(DebugResumeActionKind.Continue, third.StopId, token));
            }

            Assert.Empty((await ReadUntilAsync<ExecutionCompletedEvent>(events, token)).Summary.Errors);
            _ = await owner.GetPromptTextAsync(token);
            // Now idle again, but neither the old local stop nor the idle modal from before the script is current.
            Assert.False(await ApplyAsync(secondContext, clear: true));
            Assert.False(await ApplyAsync(idle, clear: true));
            var newIdle = Assert.IsAssignableFrom<BreakpointEditContext>(owner.CaptureBreakpointEditContext(null));
            Assert.True(await ApplyAsync(newIdle, clear: true));
            Assert.Null(owner.GetBreakpointSnapshot().Single(item => item.Id == target.Id).Tracepoint);
            Assert.Null(owner.GetBreakpointSnapshot().Single(item => item.Id == target.Id).Condition);

            Task<bool> ApplyAsync(BreakpointEditContext context, bool clear = false) => tracepoint
                ? owner.TrySetLineBreakpointTracepointAsync(target.Id, clear ? null : new("captured", ["reading"]), context, token)
                : owner.TrySetLineBreakpointPolicyAsync(target.Id, clear ? null : "$reading -eq 42",
                    clear ? null : new(BreakpointHitMode.Exactly, 1), context, token);
        }
        finally
        {
            consoleGate.Release();
            await owner.StopAsync().WaitAsync(TimeSpan.FromSeconds(5));
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task AContextCannotMoveToAPeerOrBeCapturedForAnAttachedChild()
    {
        using var timeout = CreateDeadline();
        var token = timeout.Token;
        using var child = new AttachedRunspaceFixture();
        await using var controller = new PowerShellSession("action-controller");
        await using var peer = new PowerShellSession("action-peer");
        var source = child.ScriptPath;
        var controllerLine = await controller.AddLineBreakpointAsync(source, 7, token);
        var peerLine = await peer.AddLineBreakpointAsync(source, 7, token);
        var idle = Assert.IsAssignableFrom<BreakpointEditContext>(controller.CaptureBreakpointEditContext(null));
        Assert.False(await peer.TrySetLineBreakpointPolicyAsync(peerLine.Id, "$true", null, idle, token));
        Assert.False(await peer.TrySetLineBreakpointTracepointAsync(peerLine.Id, new("peer", []), idle, token));
        try
        {
            await child.AttachGate.WaitForEntryAsync(token);
            var events = await controller.ExecuteAsync(new ExecutionRequest(child.AttachCommand), token);
            await child.WaitForAttachAsync(token);
            child.AttachGate.Release();
            var stop = (await ReadUntilAsync<DebuggerStoppedEvent>(events, token)).StopInfo;
            Assert.True(stop.IsAttachedRunspace);
            Assert.Null(controller.CaptureBreakpointEditContext(stop.StopId));
            Assert.Null(controller.CaptureBreakpointEditContext(null));
            Assert.False(await controller.TrySetLineBreakpointPolicyAsync(controllerLine.Id, "$true", null, idle, token));
            Assert.False(await controller.TrySetLineBreakpointTracepointAsync(controllerLine.Id, new("child", []), idle, token));
            Assert.False(await controller.TrySetBreakpointEnabledAsync(controllerLine.Id, false, idle, token));
            Assert.False(await controller.TryRemoveBreakpointAsync(controllerLine.Id, idle, token));
            Assert.Null(await controller.TryAddNamedBreakpointAsync(BreakpointKind.Command, "Write-Output",
                VariableBreakpointAccess.Write, null, idle, token));
            var unchanged = Assert.Single(controller.GetBreakpointSnapshot());
            Assert.Null(unchanged.Condition);
            Assert.Null(unchanged.Tracepoint);
            Assert.True(unchanged.Enabled);
            Assert.Equal(0, child.NativeBreakpointCount);

            Assert.True(await controller.TryDetachDebuggerAsync(stop, token));
            await ReadUntilAsync<ExecutionCompletedEvent>(events, token);
            await child.TailGate.WaitForEntryAsync(token);
            child.TailGate.Release();
            await child.Invocation.WaitAsync(token);
            Assert.Equal("child-tail", Assert.Single(child.Output).BaseObject);
        }
        finally
        {
            child.ReleaseGates();
            await controller.StopAsync().WaitAsync(TimeSpan.FromSeconds(5));
        }
    }

    [Fact]
    public async Task DisposingTheOwnerRetiresAnOtherwiseCurrentIdleContext()
    {
        using var timeout = CreateDeadline();
        var token = timeout.Token;
        await using var session = new PowerShellSession("retired-action-owner");
        var breakpoint = await session.AddLineBreakpointAsync(Path.Combine(Path.GetTempPath(), "retired-owner.ps1"), 1, token);
        var context = Assert.IsAssignableFrom<BreakpointEditContext>(session.CaptureBreakpointEditContext(null));
        await session.DisposeAsync();

        Assert.Null(session.CaptureBreakpointEditContext(null));
        Assert.False(await session.TrySetLineBreakpointPolicyAsync(breakpoint.Id, "$true", null, context, token));
        Assert.False(await session.TrySetLineBreakpointTracepointAsync(breakpoint.Id, new("retired", []), context, token));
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
