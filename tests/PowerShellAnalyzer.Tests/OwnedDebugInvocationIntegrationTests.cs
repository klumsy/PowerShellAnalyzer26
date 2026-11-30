using System.Threading.Channels;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;
using static PowerShellAnalyzer.PowerShell.PowerShellSession;

namespace PowerShellAnalyzer.Tests;

public sealed class OwnedDebugInvocationIntegrationTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ImportedBreakpointRequiresLiveSourceAndNeverParksAfterDetach(bool reenterReplacement)
    {
        using var deadline = Deadline();
        var token = deadline.Token;
        using var script = new Script(reenterReplacement
            ? "'entry'\n    'original breakpoint'\n& $PSCommandPath\n'outer tail'\n"
            : "'entry'\n    'original breakpoint'\n'outer tail'\n");
        await using var workbench = new PowerShellSession("origin");
        var original = await workbench.AddLineBreakpointAsync(script.Path, 2, token);
        await using var owner = new PowerShellSession("private-breakpoints");
        var invitation = Assert.IsType<OwnedDebugInvocation>(owner.PrepareOwnedDebugInvocation(script.Path, script.Text,
            reenterReplacement ? [2] : [2, 3]));
        var lease = Acquire(owner, invitation);
        var events = await owner.ExecuteOwnedDebugInvocationAsync(invitation, token);
        var entry = await ReadStopAsync(events, token);
        Assert.Equal(1, entry.Line);
        Assert.False(entry.WasOwnedScriptBreakpoint);
        Assert.True(lease.TryResume(entry.StopId, DebugResumeActionKind.Continue));
        var next = await ReadStopAsync(events, token);
        Assert.Equal((script.Path, 2, 5), (next.ScriptPath, next.Line, next.Column));
        Assert.True(next.WasOwnedScriptBreakpoint);
        var hit = Assert.Single(next.Breakpoints);
        Assert.NotEqual(original.Id, hit.Id);
        Assert.Equal(1, hit.HitCount);
        Assert.False(lease.TryDetach(entry.StopId));

        if (reenterReplacement)
        {
            await File.WriteAllTextAsync(script.Path, "'replacement entry'\n    'never execute replacement breakpoint'\n", token);
            Assert.True(lease.TryResume(next.StopId, DebugResumeActionKind.Continue));
            var failed = await FinishAsync(events, token);
            Assert.Contains("could not verify the saved-source breakpoint at line 2", failed.DebugSourceError);
            Assert.Equal(new object[] { "entry", "original breakpoint", "replacement entry" }, failed.OutputObjects);
        }
        else
        {
            Assert.True(lease.TryDetach(next.StopId));
            var detached = await FinishAsync(events, token);
            Assert.Null(detached.DebugSourceError);
            Assert.False(detached.WasStopped);
            Assert.Equal(new object[] { "entry", "original breakpoint", "outer tail" }, detached.OutputObjects);
        }

        Assert.Empty(owner.GetBreakpointSnapshot());
        Assert.Equal(original, Assert.Single(workbench.GetBreakpointSnapshot()));
    }

    private static async Task<DebugStopInfo> ReadStopAsync(ChannelReader<SessionEvent> events, CancellationToken token)
    {
        await foreach (var item in events.ReadAllAsync(token))
        {
            if (item is DebuggerStoppedEvent stopped)
            {
                return stopped.StopInfo;
            }
            Assert.IsNotType<ExecutionCompletedEvent>(item);
        }
        throw new InvalidOperationException("The invocation ended without pausing.");
    }

    [Fact]
    public async Task OnePreparedLeaseOwnsExactStopsAndUsesTheExistingLiveEventStream()
    {
        using var deadline = Deadline();
        var token = deadline.Token;
        using var gate = new DebuggerPauseTestGate();
        using var script = new Script($"$value = 41\n'live output'\n$Host.UI.WriteLine('leased host')\n{gate.Call}\n$value++\n$value\n");
        await using var owner = new PowerShellSession("owned-stream");
        await using var other = new PowerShellSession("unrelated");
        var invitation = Prepare(owner, script);
        var identity = invitation.Identity;
        Assert.Equal(Environment.ProcessId, identity.ProcessId);
        Assert.Equal(owner.ActiveLocalRunspaceId, identity.RunspaceId);
        Assert.Null(owner.TryAcquireOwnedDebugLease(invitation, identity with { ProcessId = -1 }));
        Assert.Null(owner.TryAcquireOwnedDebugLease(invitation, identity with { RunspaceId = Guid.NewGuid() }));
        Assert.Null(owner.TryAcquireOwnedDebugLease(invitation, identity with { InvocationId = Guid.NewGuid() }));
        Assert.Null(other.TryAcquireOwnedDebugLease(invitation, identity));
        var copy = new OwnedDebugInvocation(owner, identity, invitation.Request);
        Assert.Null(owner.TryAcquireOwnedDebugLease(copy, identity));
        await Assert.ThrowsAsync<InvalidOperationException>(() => owner.ExecuteOwnedDebugInvocationAsync(invitation, token));
        var claims = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() => owner.TryAcquireOwnedDebugLease(invitation, identity))));
        var lease = Assert.Single(claims.OfType<OwnedDebugLease>());
        await Assert.ThrowsAsync<InvalidOperationException>(() => other.ExecuteOwnedDebugInvocationAsync(invitation, token));

        try
        {
            var events = await owner.ExecuteOwnedDebugInvocationAsync(invitation, token);
            Assert.IsType<ExecutionStartedEvent>(await events.ReadAsync(token));
            var first = Assert.IsType<DebuggerStoppedEvent>(await events.ReadAsync(token)).StopInfo;
            Assert.Equal((script.Path, 1, false), (first.ScriptPath, first.Line, first.IsAttachedRunspace));
            Assert.DoesNotContain(first.Locals, local => local is { Name: "value", DisplayValue: "41" });
            Assert.Empty(first.Breakpoints);
            Assert.False(await owner.TryResumeDebuggerAsync(DebugResumeActionKind.Stop, first.StopId, token));
            Assert.False(await owner.TryExecuteDebuggerCommandAsync(new(Guid.NewGuid(), first.StopId,
                first.ActiveFrameIndex, "throw 'not the lease'"), token));
            Assert.False(await owner.RequestDebuggerPauseAsync(token));
            await Assert.ThrowsAsync<InvalidOperationException>(() => owner.ExecuteOwnedDebugInvocationAsync(invitation, token));
            Assert.True(lease.TryResume(first.StopId, DebugResumeActionKind.StepOver));
            Assert.Equal(DebugResumeActionKind.StepOver, Assert.IsType<DebuggerResumedEvent>(await events.ReadAsync(token)).Action);
            var second = Assert.IsType<DebuggerStoppedEvent>(await events.ReadAsync(token)).StopInfo;
            Assert.Equal(2, second.Line);
            Assert.NotEqual(first.StopId, second.StopId);
            Assert.False(lease.TryResume(first.StopId, DebugResumeActionKind.Stop));
            Assert.False(lease.TryDetach(first.StopId));
            Assert.True(lease.TryResume(second.StopId, DebugResumeActionKind.Continue));

            await gate.Entered.WaitAsync(token);
            Assert.Equal(DebugResumeActionKind.Continue, Assert.IsType<DebuggerResumedEvent>(await events.ReadAsync(token)).Action);
            var live = new List<SessionEvent>();
            using var liveDeadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            liveDeadline.CancelAfter(TimeSpan.FromSeconds(5));
            try
            {
                while (!live.OfType<OutputReceivedEvent>().Any() ||
                    !live.OfType<ConsoleTextReceivedEvent>().Any(e => e.Text.Contains("leased host", StringComparison.Ordinal)))
                {
                    var item = await events.ReadAsync(liveDeadline.Token);
                    Assert.IsNotType<ExecutionCompletedEvent>(item);
                    live.Add(item);
                }
            }
            catch (OperationCanceledException exception)
            {
                throw new InvalidOperationException($"Expected live host and output events; received {string.Join("; ", live)}", exception);
            }
            Assert.Equal("live output", Assert.Single(live.OfType<OutputReceivedEvent>()).Value);
            Assert.False(lease.Completion.IsCompleted);
            gate.Release();
            var summary = await FinishAsync(events, token);
            Assert.Equal(new object[] { "live output", 42 }, summary.OutputObjects);
            Assert.False(summary.WasStopped);
            Assert.Empty(summary.Errors);
            Assert.Equal(OwnedDebugLeaseEnd.InvocationRetired, await lease.Completion.WaitAsync(token));
            Assert.False(lease.TryResume(second.StopId, DebugResumeActionKind.Continue));
            Assert.Null(owner.TryAcquireOwnedDebugLease(invitation, identity));

            var nextInvocation = Prepare(owner, script);
            Assert.Equal(identity.RunspaceId, nextInvocation.Identity.RunspaceId);
            Assert.NotEqual(identity.InvocationId, nextInvocation.Identity.InvocationId);
            var nextLease = Acquire(owner, nextInvocation);
            var nextEvents = await owner.ExecuteOwnedDebugInvocationAsync(nextInvocation, token);
            var nextStop = await ReadEntryAsync(nextEvents, token);
            Assert.False(lease.TryResume(nextStop.StopId, DebugResumeActionKind.Stop));
            Assert.False(lease.TryDetach(nextStop.StopId));
            Assert.True(nextLease.TryResume(nextStop.StopId, DebugResumeActionKind.Stop));
            Assert.True((await FinishAsync(nextEvents, token)).WasStopped);
        }
        finally
        {
            gate.Release();
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DetachOnlyReleasesTheLeaseAndNeverCancelsItsInvocation(bool paused)
    {
        using var deadline = Deadline();
        var token = deadline.Token;
        using var gate = new DebuggerPauseTestGate();
        using var script = new Script($"{gate.Call}\n'after detach'\n");
        await using var owner = new PowerShellSession("owned-detach");
        var breakpoint = await owner.AddLineBreakpointAsync(script.Path, 2, token);
        var invitation = Prepare(owner, script);
        var lease = Acquire(owner, invitation);
        try
        {
            var events = await owner.ExecuteOwnedDebugInvocationAsync(invitation, token);
            var stop = await ReadEntryAsync(events, token);
            Assert.False(lease.TryDetach(null));
            Assert.False(lease.TryDetach(stop.StopId + 1));
            if (paused)
            {
                Assert.True(lease.TryDetach(stop.StopId));
            }
            else
            {
                Assert.True(lease.TryResume(stop.StopId, DebugResumeActionKind.Continue));
                await gate.Entered.WaitAsync(token);
                Assert.False(lease.TryDetach(stop.StopId));
                Assert.True(lease.TryDetach(null));
            }

            Assert.Equal(OwnedDebugLeaseEnd.Detached, await lease.Completion.WaitAsync(token));
            Assert.False(lease.TryResume(stop.StopId, DebugResumeActionKind.Stop));
            Assert.False(lease.TryDetach(null));
            await gate.Entered.WaitAsync(token);
            Assert.Equal(DebugResumeActionKind.Continue, Assert.IsType<DebuggerResumedEvent>(await events.ReadAsync(token)).Action);
            gate.Release();
            var summary = await FinishAsync(events, token);
            Assert.Equal("after detach", Assert.Single(summary.OutputObjects));
            Assert.False(summary.WasStopped);
            var normal = Assert.Single(owner.GetBreakpointSnapshot());
            Assert.Equal(breakpoint.Id, normal.Id);
            Assert.Equal(1, normal.HitCount);
        }
        finally
        {
            gate.Release();
        }
    }

    [Fact]
    public async Task DetachDuringNativeSnapshotConstructionPreventsStopPublication()
    {
        using var deadline = Deadline();
        var token = deadline.Token;
        using var gate = new DebuggerPauseTestGate();
        using var script = new Script("$global:psaOwnedSnapshotArmed = $true\n'after the private callback'\n");
        await using var owner = new PowerShellSession("owned-publication-race");
        var setup = await owner.ExecuteAsync(new ExecutionRequest($$"""
            $PSDefaultParameterValues['Get-Variable:Include'] = {
                if ($global:psaOwnedSnapshotArmed) { {{gate.Call}} }
                '*'
            }
            """), token);
        Assert.Empty((await FinishAsync(setup, token)).Errors);
        await owner.AddLineBreakpointAsync(script.Path, 2, token);
        var invitation = Prepare(owner, script);
        var lease = Acquire(owner, invitation);
        try
        {
            var events = await owner.ExecuteOwnedDebugInvocationAsync(invitation, token);
            var first = await ReadEntryAsync(events, token);
            Assert.True(lease.TryResume(first.StopId, DebugResumeActionKind.Continue));
            Assert.IsType<DebuggerResumedEvent>(await events.ReadAsync(token));
            await gate.Entered.WaitAsync(token);
            // The SDK is stopped, but the session has not granted the callback a StopId.
            Assert.True(owner.NativeRunspace.Debugger.InBreakpoint);
            Assert.True(lease.TryDetach(null));
            gate.Release();
            var summary = await FinishAsync(events, token);
            Assert.Equal("after the private callback", Assert.Single(summary.OutputObjects));
            Assert.False(summary.WasStopped);
            Assert.Equal(OwnedDebugLeaseEnd.Detached, await lease.Completion.WaitAsync(token));
        }
        finally
        {
            gate.Release();
        }
    }

    [Fact]
    public async Task OwnerCancellationAtEntryDoesNotRunTheStatementOrCancelQueuedExecution()
    {
        using var deadline = Deadline();
        var token = deadline.Token;
        using var cancellation = new CancellationTokenSource();
        using var script = new Script("[IO.File]::WriteAllText((Join-Path $PSScriptRoot 'executed'), 'yes')\n'unreachable'\n");
        var marker = Path.Combine(Path.GetDirectoryName(script.Path)!, "executed");
        await using var owner = new PowerShellSession("owned-cancel");
        var invitation = Prepare(owner, script);
        var lease = Acquire(owner, invitation);
        var events = await owner.ExecuteOwnedDebugInvocationAsync(invitation, cancellation.Token);
        var stop = await ReadEntryAsync(events, token);
        Assert.Equal((script.Path, 1), (stop.ScriptPath, stop.Line));
        Assert.False(File.Exists(marker));
        var next = owner.ExecuteAsync(new ExecutionRequest("'queued ordinary invocation'"), token);
        await cancellation.CancelAsync();
        Assert.Equal(DebugResumeActionKind.Stop, Assert.IsType<DebuggerResumedEvent>(await events.ReadAsync(token)).Action);
        var canceled = await FinishAsync(events, token);
        Assert.True(canceled.WasStopped);
        Assert.Empty(canceled.OutputObjects);
        Assert.False(File.Exists(marker));
        Assert.Equal(OwnedDebugLeaseEnd.InvocationRetired, await lease.Completion.WaitAsync(token));
        Assert.False(lease.TryDetach(stop.StopId));
        Assert.Equal("queued ordinary invocation", Assert.Single((await FinishAsync(await next, token)).OutputObjects));
    }

    [Fact]
    public async Task ExactStopAndDetachCannotBothWinTheSameNativeStop()
    {
        using var deadline = Deadline();
        var token = deadline.Token;
        using var script = new Script("'tail'\n");
        await using var owner = new PowerShellSession("owned-stop-or-detach");
        var invitation = Prepare(owner, script);
        var lease = Acquire(owner, invitation);
        var events = await owner.ExecuteOwnedDebugInvocationAsync(invitation, token);
        var stop = await ReadEntryAsync(events, token);
        var decisions = await Task.WhenAll(Task.Run(() => lease.TryResume(stop.StopId, DebugResumeActionKind.Stop)),
            Task.Run(() => lease.TryDetach(stop.StopId)));
        Assert.Single(decisions, static won => won);
        Assert.False(lease.TryDetach(null));
        var resumed = Assert.IsType<DebuggerResumedEvent>(await events.ReadAsync(token));
        Assert.Equal(decisions[0] ? DebugResumeActionKind.Stop : DebugResumeActionKind.Continue, resumed.Action);
        var summary = await FinishAsync(events, token);
        Assert.Equal(decisions[0], summary.WasStopped);
        if (decisions[0])
        {
            Assert.Empty(summary.OutputObjects);
        }
        else
        {
            Assert.Equal("tail", Assert.Single(summary.OutputObjects));
        }
        Assert.Equal(decisions[0] ? OwnedDebugLeaseEnd.InvocationRetired : OwnedDebugLeaseEnd.Detached,
            await lease.Completion.WaitAsync(token));
    }

    [Fact]
    public async Task PreCanceledOwnerConsumesOnlyItsOwnReservationWithoutStarting()
    {
        using var deadline = Deadline();
        var token = deadline.Token;
        using var script = new Script("throw 'never started'\n");
        await using var owner = new PowerShellSession("owned-pre-canceled");
        var invitation = Prepare(owner, script);
        var lease = Acquire(owner, invitation);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => owner.ExecuteOwnedDebugInvocationAsync(invitation, new CancellationToken(true)));
        Assert.Equal(OwnedDebugLeaseEnd.InvocationRetired, await lease.Completion.WaitAsync(token));
        Assert.Null(owner.TryAcquireOwnedDebugLease(invitation, invitation.Identity));
        Assert.Equal("ordinary", Assert.Single((await FinishAsync(await owner.ExecuteAsync(new ExecutionRequest("'ordinary'"), token), token)).OutputObjects));
    }

    [Fact]
    public async Task ForwardedChildStopCannotBecomeOwnedAndCancellationOnlyStopsTheController()
    {
        using var deadline = Deadline();
        var token = deadline.Token;
        using var cancellation = new CancellationTokenSource();
        using var child = new AttachedRunspaceFixture();
        using var script = new Script(child.AttachCommand + "\n'controller tail'\n");
        await using var owner = new PowerShellSession("owned-forwarded-stop");
        var invitation = Prepare(owner, script);
        var lease = Acquire(owner, invitation);
        try
        {
            var events = await owner.ExecuteOwnedDebugInvocationAsync(invitation, cancellation.Token);
            var first = await ReadEntryAsync(events, token);
            Assert.True(lease.TryResume(first.StopId, DebugResumeActionKind.Continue));
            Assert.IsType<DebuggerResumedEvent>(await events.ReadAsync(token));
            await child.WaitForAttachAsync(token);
            child.AttachGate.Release();
            // The child must pass through its forwarded native stop without parking on our lease.
            await child.TailGate.WaitForEntryAsync(token);
            Assert.False(child.Invocation.IsCompleted);
            await cancellation.CancelAsync();
            var summary = await FinishAsync(events, token);
            Assert.True(summary.WasStopped);
            Assert.DoesNotContain("controller tail", summary.OutputObjects);
            Assert.False(child.IsAttached);
            Assert.False(child.Invocation.IsCompleted);
            Assert.Equal(OwnedDebugLeaseEnd.InvocationRetired, await lease.Completion.WaitAsync(token));
            child.TailGate.Release();
            await child.Invocation.WaitAsync(token);
            Assert.Equal("child-tail", Assert.Single(child.Output).BaseObject);
        }
        finally
        {
            child.ReleaseGates();
        }
    }

    [Fact]
    public async Task InterveningAdmissionRetiresTheReservationAndChangedSourceNeverStarts()
    {
        using var deadline = Deadline();
        var token = deadline.Token;
        using var script = new Script("'original'\n");
        await using var owner = new PowerShellSession("owned-stale");
        var stale = Prepare(owner, script);
        var previous = Acquire(owner, stale);
        await FinishAsync(await owner.ExecuteAsync(new ExecutionRequest("'different invocation'"), token), token);
        Assert.Equal(OwnedDebugLeaseEnd.InvocationRetired, await previous.Completion.WaitAsync(token));
        await Assert.ThrowsAsync<InvalidOperationException>(() => owner.ExecuteOwnedDebugInvocationAsync(stale, token));
        var invitation = Prepare(owner, script);
        var lease = Acquire(owner, invitation);
        await File.WriteAllTextAsync(script.Path, "'replacement'", token);
        var summary = await FinishAsync(await owner.ExecuteOwnedDebugInvocationAsync(invitation, token), token);
        Assert.Contains("changed on disk", summary.DebugSourceError, StringComparison.Ordinal);
        Assert.Empty(summary.OutputObjects);
        Assert.Equal(OwnedDebugLeaseEnd.InvocationRetired, await lease.Completion.WaitAsync(token));
    }

    private static OwnedDebugInvocation Prepare(PowerShellSession session, Script script) =>
        Assert.IsType<OwnedDebugInvocation>(session.PrepareOwnedDebugInvocation(script.Path, script.Text));

    private static OwnedDebugLease Acquire(PowerShellSession session, OwnedDebugInvocation invocation) =>
        Assert.IsType<OwnedDebugLease>(session.TryAcquireOwnedDebugLease(invocation, invocation.Identity));

    private static async Task<DebugStopInfo> ReadEntryAsync(ChannelReader<SessionEvent> events, CancellationToken token)
    {
        Assert.IsType<ExecutionStartedEvent>(await events.ReadAsync(token));
        return Assert.IsType<DebuggerStoppedEvent>(await events.ReadAsync(token)).StopInfo;
    }

    private static async Task<ExecutionSummary> FinishAsync(ChannelReader<SessionEvent> events, CancellationToken token)
    {
        var completions = new List<ExecutionCompletedEvent>();
        await foreach (var item in events.ReadAllAsync(token))
        {
            Assert.IsNotType<DebuggerStoppedEvent>(item);
            if (item is ExecutionCompletedEvent completion)
            {
                completions.Add(completion);
            }
        }
        return Assert.Single(completions).Summary;
    }

    private static CancellationTokenSource Deadline()
    {
        var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(15));
        return deadline;
    }

    private sealed class Script : IDisposable
    {
        private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("psa-owned-invocation-");

        public Script(string source)
        {
            Path = System.IO.Path.Combine(_directory.FullName, "owned script.ps1");
            Text = source;
            File.WriteAllText(Path, source);
        }

        public string Path { get; }
        public string Text { get; }
        public void Dispose() => _directory.Delete(recursive: true);
    }
}
