using System.Threading.Channels;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class BreakpointMuteIntegrationTests
{
    [Fact]
    public async Task MuteFreezesOwnedHitsAndActionsWithoutChangingNativeIdentityOrOtherBreakpoints()
    {
        using var deadline = Deadline();
        var token = deadline.Token;
        using var script = new Script("""
            $muteProbe = 7
            $null = $muteProbe
            Write-Output $muteProbe
            $null = 'trace'
            $null = 'custom'
            $null = 'ordinary console breakpoint'
            "$global:psaMuteConditionHits/$global:psaMuteCustomHits"
            """);
        await using var session = new PowerShellSession("mute-owned");
        var variable = await session.AddNamedBreakpointAsync(BreakpointKind.Variable, "muteProbe",
            VariableBreakpointAccess.Write, script.Path, token);
        var line = await session.AddLineBreakpointAsync(script.Path, 2, token);
        Assert.True(await session.SetLineBreakpointConditionAsync(line.Id, "$($global:psaMuteConditionHits++; $true)", token));
        var command = await session.AddNamedBreakpointAsync(BreakpointKind.Command, "Write-Output",
            sourcePath: script.Path, cancellationToken: token);
        var trace = await session.AddLineBreakpointAsync(script.Path, 4, token);
        Assert.True(await session.SetLineBreakpointTracepointAsync(trace.Id, new TracepointInfo("trace", []), token));
        await RunAsync(session, new ExecutionRequest($$"""
            $global:psaMuteConditionHits = 0
            $global:psaMuteCustomHits = 0
            $null = Set-PSBreakpoint -Script {{script.QuotedPath}} -Line 5 -Action { $global:psaMuteCustomHits++ }
            $null = Set-PSBreakpoint -Script {{script.QuotedPath}} -Line 6
            """), token);
        var console = Assert.Single(session.GetBreakpointSnapshot(), breakpoint => !breakpoint.IsWorkspaceOwned && !breakpoint.HasCustomAction);
        var custom = Assert.Single(session.GetBreakpointSnapshot(), breakpoint => breakpoint.HasCustomAction);
        var debugger = session.NativeRunspace.Debugger;
        var native = session.GetBreakpointSnapshot().ToDictionary(breakpoint => breakpoint.Id, breakpoint => debugger.GetBreakpoint(breakpoint.Id));

        var baseline = await RunAsync(session, script.Request(), token);
        Assert.Equal(new[] { variable.Id, line.Id, command.Id, console.Id }, StopIds(baseline));
        Assert.Equal(trace.Id, Assert.Single(baseline.OfType<TracepointHitEvent>()).Hit.BreakpointId);
        Assert.Equal("1/1", Completion(baseline).OutputObjects.Last());

        IPowerShellSession contract = session;
        Assert.True(await contract.TrySetWorkspaceBreakpointsMutedAsync(true, token));
        Assert.True(contract.WorkspaceBreakpointsMuted);
        Assert.True(await contract.TrySetWorkspaceBreakpointsMutedAsync(true, token));
        foreach (var breakpoint in session.GetBreakpointSnapshot())
        {
            Assert.True(breakpoint.Enabled);
            Assert.Equal(breakpoint.IsWorkspaceOwned, breakpoint.IsMuted);
            Assert.Same(native[breakpoint.Id], debugger.GetBreakpoint(breakpoint.Id));
            Assert.Equal(!breakpoint.IsWorkspaceOwned, native[breakpoint.Id].Enabled);
        }

        var muted = await RunAsync(session, script.Request(), token);
        Assert.Equal(new[] { console.Id }, StopIds(muted));
        Assert.Empty(muted.OfType<TracepointHitEvent>());
        Assert.Equal("1/2", Completion(muted).OutputObjects.Last());
        Assert.All(session.GetBreakpointSnapshot(), breakpoint =>
            Assert.Equal(breakpoint.IsWorkspaceOwned ? 1 : 2, breakpoint.HitCount));
        Assert.Same(native[custom.Id], debugger.GetBreakpoint(custom.Id));

        Assert.True(await contract.TrySetWorkspaceBreakpointsMutedAsync(false, token));
        Assert.False(contract.WorkspaceBreakpointsMuted);
        var unmuted = await RunAsync(session, script.Request(), token);
        Assert.Equal(new[] { variable.Id, line.Id, command.Id, console.Id }, StopIds(unmuted));
        Assert.Equal(2, Assert.Single(unmuted.OfType<TracepointHitEvent>()).Hit.HitCount);
        Assert.Equal("2/3", Completion(unmuted).OutputObjects.Last());
        Assert.All(session.GetBreakpointSnapshot(), breakpoint =>
        {
            Assert.False(breakpoint.IsMuted);
            Assert.Same(native[breakpoint.Id], debugger.GetBreakpoint(breakpoint.Id));
            Assert.Equal(breakpoint.IsWorkspaceOwned ? 2 : 3, breakpoint.HitCount);
        });
    }

    [Fact]
    public async Task BindingAndDesiredStateChangesWhileMutedDoNotEnableTheNativeBreakpoint()
    {
        using var deadline = Deadline();
        var token = deadline.Token;
        using var script = new Script("'first'\n'pending'\n'moved'\n'disabled'");
        await using var session = new PowerShellSession("mute-binding");
        var moved = await session.AddLineBreakpointAsync(script.Path, 1, token);
        var pending = await session.AddLineBreakpointAsync(script.Path, 2, token, deferBinding: true);
        var disabled = await session.AddLineBreakpointAsync(script.Path, 4, token);
        Assert.True(await session.SetBreakpointEnabledAsync(disabled.Id, false, token));

        Assert.True(await session.TrySetWorkspaceBreakpointsMutedAsync(true, token));
        var added = await session.RestoreWorkspaceBreakpointAsync(
            new(session.Name, BreakpointKind.Command, SourcePath: null, Line: 0, Column: 0,
                Enabled: true, Target: "Write-Warning"), cancellationToken: token);
        Assert.True(added is { Enabled: true, IsMuted: true });
        Assert.True(await session.SetBreakpointEnabledAsync(moved.Id, false, token));
        Assert.True(await session.SetLineBreakpointConditionAsync(moved.Id, "$true", token));
        await session.UpdateWorkspaceLineBindingsAsync(script.Path, [new(moved.Id, 3)], token);
        Assert.False(Snapshot(moved.Id).Enabled);

        await RunAsync(session, new ExecutionRequest($"$null = Enable-PSBreakpoint -Id {moved.Id}"), token);
        var muted = await RunAsync(session, script.Request(), token);
        Assert.Empty(StopIds(muted));
        Assert.True(Snapshot(moved.Id) is { Enabled: true, IsMuted: true, Line: 3, Condition: "$true" });
        Assert.True(Snapshot(pending.Id) is { Enabled: true, IsMuted: true, IsBindingSuppressed: true });
        Assert.All(session.NativeRunspace.Debugger.GetBreakpoints(), item => Assert.False(item.Enabled));

        var dirty = await RunAsync(session, script.Request() with
        {
            ExpectedSavedFileText = null,
            FileTextOverride = "# inserted\n" + script.Source,
            LineBreakpointTargets = [new(moved.Id, 4), new(pending.Id, 3)]
        }, token);
        Assert.Empty(StopIds(dirty));
        Assert.True(Snapshot(moved.Id) is { Enabled: true, IsMuted: true, Line: 3, IsBindingSuppressed: false });
        Assert.True(Snapshot(pending.Id) is { Enabled: true, IsMuted: true, Line: 2, IsBindingSuppressed: true });

        Assert.True(await session.TrySetWorkspaceBreakpointsMutedAsync(false, token));
        Assert.True(Snapshot(pending.Id) is { Enabled: true, IsMuted: false, IsBindingSuppressed: true });
        Assert.False(session.NativeRunspace.Debugger.GetBreakpoint(pending.Id).Enabled);
        Assert.False(session.NativeRunspace.Debugger.GetBreakpoint(disabled.Id).Enabled);
        Assert.True(session.NativeRunspace.Debugger.GetBreakpoint(added.Id).Enabled);
        Assert.Equal(new[] { moved.Id }, StopIds(await RunAsync(session, script.Request(), token)));

        await session.UpdateWorkspaceLineBindingsAsync(script.Path, [new(pending.Id, 2)], token);
        Assert.Equal(new[] { pending.Id, moved.Id }, StopIds(await RunAsync(session, script.Request(), token)));

        BreakpointInfo Snapshot(int id) => Assert.Single(session.GetBreakpointSnapshot(), item => item.Id == id);
    }

    [Fact]
    public async Task BusyAndPausedRequestsRejectWithoutRetargetingAndAnIndependentSessionCanMute()
    {
        using var deadline = Deadline();
        var token = deadline.Token;
        using var gate = new DebuggerPauseTestGate();
        using var script = new Script($"{gate.Call}\n'break here'\n'done'");
        await using var session = new PowerShellSession("mute-active");
        await using var peer = new PowerShellSession("mute-peer");
        var breakpoint = await session.AddLineBreakpointAsync(script.Path, 2, token);
        var reader = await session.ExecuteAsync(script.Request(), token);
        try
        {
            await gate.Entered.WaitAsync(token);
            Assert.False(await session.TrySetWorkspaceBreakpointsMutedAsync(true, token));
            Assert.True(await peer.TrySetWorkspaceBreakpointsMutedAsync(true, token));
            Assert.True(peer.WorkspaceBreakpointsMuted);
            gate.Release();

            var stop = await ReadStopAsync(reader, token);
            Assert.Equal(breakpoint.Id, Assert.Single(stop.Breakpoints).Id);
            Assert.False(await session.TrySetWorkspaceBreakpointsMutedAsync(true, token));
            Assert.False(session.WorkspaceBreakpointsMuted);
            Assert.True(session.NativeRunspace.Debugger.GetBreakpoint(breakpoint.Id).Enabled);
            Assert.True(await session.TryResumeDebuggerAsync(DebugResumeActionKind.Continue, stop.StopId, token));
            Assert.Empty(StopIds(await DrainAsync(session, reader, token)));
            Assert.False(session.WorkspaceBreakpointsMuted);
            Assert.True(await session.TrySetWorkspaceBreakpointsMutedAsync(true, token));
        }
        finally
        {
            gate.Release();
        }
    }

    [Fact]
    public async Task StepAndRunToCursorCanStillStopWhileWorkspaceBreakpointsAreMuted()
    {
        using var deadline = Deadline();
        var token = deadline.Token;
        using var script = new Script("$item = 1\n$item++\n$item");
        await using var session = new PowerShellSession("mute-explicit-debugger");
        await session.AddLineBreakpointAsync(script.Path, 2, token);
        Assert.True(await session.TrySetWorkspaceBreakpointsMutedAsync(true, token));
        var reader = await session.ExecuteAsync(script.Request() with { StepAtEntry = true }, token);
        var first = await ReadStopAsync(reader, token);
        Assert.Equal(1, first.Line);
        Assert.Empty(first.Breakpoints);
        Assert.Equal(RunToCursorResult.Started, await session.RunToCursorAsync(
            new(first.StopId, script.Path, script.Source, Line: 3), token));
        var cursor = await ReadStopAsync(reader, token);
        Assert.True(cursor.WasRunToCursor);
        Assert.Equal(3, cursor.Line);
        Assert.Empty(cursor.Breakpoints);
        Assert.True(await session.TryResumeDebuggerAsync(DebugResumeActionKind.Continue, cursor.StopId, token));
        Assert.Equal(2, Assert.Single(Completion(await DrainAsync(session, reader, token)).OutputObjects));
        Assert.Equal(0, Assert.Single(session.GetBreakpointSnapshot()).HitCount);
    }

    private static async Task<DebugStopInfo> ReadStopAsync(ChannelReader<SessionEvent> reader, CancellationToken token)
    {
        await foreach (var item in reader.ReadAllAsync(token))
        {
            Assert.IsNotType<ExecutionCompletedEvent>(item);
            if (item is DebuggerStoppedEvent stopped)
            {
                return stopped.StopInfo;
            }
        }
        throw new InvalidOperationException("Expected a native debugger stop.");
    }

    private static async Task<IReadOnlyList<SessionEvent>> RunAsync(
        PowerShellSession session, ExecutionRequest request, CancellationToken token) =>
        await DrainAsync(session, await session.ExecuteAsync(request, token), token);

    private static async Task<IReadOnlyList<SessionEvent>> DrainAsync(
        PowerShellSession session, ChannelReader<SessionEvent> reader, CancellationToken token)
    {
        var events = new List<SessionEvent>();
        await foreach (var item in reader.ReadAllAsync(token))
        {
            events.Add(item);
            if (item is DebuggerStoppedEvent stopped)
            {
                Assert.True(await session.TryResumeDebuggerAsync(DebugResumeActionKind.Continue, stopped.StopInfo.StopId, token));
            }
        }
        Assert.Empty(Completion(events).Errors);
        // Completion is projected before the session has released the execution gate.
        await session.GetPromptTextAsync(token);
        return events;
    }

    private static IEnumerable<int> StopIds(IReadOnlyList<SessionEvent> events) =>
        events.OfType<DebuggerStoppedEvent>().Select(item => Assert.Single(item.StopInfo.Breakpoints).Id);

    private static ExecutionSummary Completion(IReadOnlyList<SessionEvent> events) =>
        Assert.Single(events.OfType<ExecutionCompletedEvent>()).Summary;

    private static CancellationTokenSource Deadline()
    {
        var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(20));
        return deadline;
    }

    private sealed class Script : IDisposable
    {
        private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("psa-breakpoint-mute-");

        public Script(string source)
        {
            Path = System.IO.Path.Combine(_directory.FullName, "mute.ps1");
            Source = source;
            File.WriteAllText(Path, source);
        }

        public string Path { get; }
        public string Source { get; }
        public string QuotedPath => $"'{Path.Replace("'", "''", StringComparison.Ordinal)}'";
        public string Invocation => $"& {QuotedPath}";

        public ExecutionRequest Request() => new(Invocation, ExecutionKind.File, SourcePath: Path,
            StartInDebugger: true, ExpectedSavedFileText: Source);

        public void Dispose() => _directory.Delete(recursive: true);
    }
}
