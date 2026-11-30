using System.Threading.Channels;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class BreakpointConditionIntegrationTests
{
    [Fact]
    public async Task RebindsSameNativeBreakpointWhileSuspendedAndTestsTheActualHitScope()
    {
        using var script = new BreakpointScript();
        await using var session = new PowerShellSession("conditional-breakpoints");
        using var timeout = CreateTimeout();
        var ct = timeout.Token;
        var loop = Assert.IsType<BreakpointInfo>(await session.ToggleLineBreakpointAsync(script.Path, 4, cancellationToken: ct));
        var after = Assert.IsType<BreakpointInfo>(await session.ToggleLineBreakpointAsync(script.Path, 8, cancellationToken: ct));
        const string initial = "$item -eq 2 -and $target -eq 42";
        Assert.True(await session.SetLineBreakpointConditionAsync(loop.Id, initial, ct));

        var events = await session.ExecuteAsync(new ExecutionRequest(script.Invocation, ExecutionKind.File, script.Path, script.Path), ct);
        await AssertLoopStopAsync(2, initial, hitCount: 2);
        await Assert.ThrowsAsync<InvalidOperationException>(() => session.SetLineBreakpointConditionAsync(loop.Id, "$item -eq (", ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() => session.SetLineBreakpointConditionAsync(loop.Id, "$true; break", ct));
        Assert.Contains(loop with { Condition = initial, HitCount = 2 }, session.GetBreakpointSnapshot());

        const string updated = "$item -eq 4";
        Assert.True(await session.SetLineBreakpointConditionAsync(loop.Id, updated, ct));
        var changed = Assert.IsType<BreakpointChangedEvent>(await ReadNextAsync(events, ct));
        Assert.False(changed.IsRemoved);
        Assert.Equal(loop with { Condition = updated }, changed.Breakpoint);
        Assert.Contains(after, session.GetBreakpointSnapshot());
        await session.ResumeDebuggerAsync(DebugResumeActionKind.Continue, ct);
        await AssertLoopStopAsync(4, updated, hitCount: 2);

        Assert.True(await session.SetLineBreakpointConditionAsync(loop.Id, "  ", ct));
        await session.ResumeDebuggerAsync(DebugResumeActionKind.Continue, ct);
        await AssertLoopStopAsync(5, null, hitCount: 1);
        await session.ResumeDebuggerAsync(DebugResumeActionKind.Continue, ct);
        var lastStop = Assert.IsType<DebuggerStoppedEvent>(await ReadStopOrCompletionAsync(events, ct)).StopInfo;
        Assert.Equal(after with { HitCount = 1 }, Assert.Single(lastStop.Breakpoints));
        await session.ResumeDebuggerAsync(DebugResumeActionKind.Continue, ct);
        var summary = Assert.IsType<ExecutionCompletedEvent>(await ReadStopOrCompletionAsync(events, ct)).Summary;
        Assert.Empty(summary.Errors);
        Assert.Equal(new object[] { "item=1", "item=2", "item=3", "item=4", "item=5", "after" }, summary.OutputObjects);

        async Task AssertLoopStopAsync(int item, string? condition, int hitCount)
        {
            var stop = Assert.IsType<DebuggerStoppedEvent>(await ReadStopOrCompletionAsync(events, ct)).StopInfo;
            Assert.Equal(script.Path, stop.ScriptPath);
            Assert.Equal(4, stop.Line);
            Assert.Contains(stop.Locals, local => local.Name == "item" && local.DisplayValue == item.ToString());
            Assert.Equal(loop with { Condition = condition, HitCount = hitCount }, Assert.Single(stop.Breakpoints));
        }
    }

    [Fact]
    public async Task PreservesDisabledStateAndConsoleActions()
    {
        using var script = new BreakpointScript();
        await using var session = new PowerShellSession("breakpoint-action-ownership");
        using var timeout = CreateTimeout();
        var ct = timeout.Token;
        var events = await session.ExecuteAsync(new ExecutionRequest($"Set-PSBreakpoint -Script {script.QuotedPath} -Line 8 -Action {{ break }} | Out-Null"), ct);
        Assert.IsType<ExecutionCompletedEvent>(await ReadStopOrCompletionAsync(events, ct));
        var custom = Assert.Single(session.GetBreakpointSnapshot());
        Assert.True(custom.HasCustomAction);
        await Assert.ThrowsAsync<InvalidOperationException>(() => session.SetLineBreakpointConditionAsync(custom.Id, "$false", ct));

        var loop = Assert.IsType<BreakpointInfo>(await session.ToggleLineBreakpointAsync(script.Path, 4, cancellationToken: ct));
        Assert.True(await session.SetBreakpointEnabledAsync(loop.Id, false, ct));
        Assert.True(await session.SetLineBreakpointConditionAsync(loop.Id, "$true", ct));
        Assert.Contains(loop with { Enabled = false, Condition = "$true" }, session.GetBreakpointSnapshot());
        events = await session.ExecuteAsync(new ExecutionRequest(script.Invocation, ExecutionKind.File, script.Path, script.Path), ct);
        var stop = Assert.IsType<DebuggerStoppedEvent>(await ReadStopOrCompletionAsync(events, ct)).StopInfo;
        Assert.Equal(custom with { HitCount = 1 }, Assert.Single(stop.Breakpoints));
        await session.ResumeDebuggerAsync(DebugResumeActionKind.Continue, ct);
        Assert.IsType<ExecutionCompletedEvent>(await ReadStopOrCompletionAsync(events, ct));
    }

    private static CancellationTokenSource CreateTimeout()
    {
        var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        return timeout;
    }

    private static async Task<SessionEvent> ReadStopOrCompletionAsync(ChannelReader<SessionEvent> events, CancellationToken ct)
    {
        while (true)
        {
            var item = await ReadNextAsync(events, ct);
            if (item is DebuggerStoppedEvent or ExecutionCompletedEvent)
            {
                return item;
            }
        }
    }

    private static ValueTask<SessionEvent> ReadNextAsync(ChannelReader<SessionEvent> events, CancellationToken ct) => events.ReadAsync(ct);

    private sealed class BreakpointScript : IDisposable
    {
        private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("psa-breakpoint-");

        public BreakpointScript() => File.WriteAllText(Path, """
            function Invoke-Target {
                param([int] $target)
                foreach ($item in 1..5) {
                    "item=$item"
                }
            }
            Invoke-Target 42
            'after'
            """);

        public string Path => System.IO.Path.Combine(_directory.FullName, "condition.ps1");
        public string QuotedPath => $"'{Path.Replace("'", "''", StringComparison.Ordinal)}'";
        public string Invocation => $"& {QuotedPath}";

        public void Dispose() => _directory.Delete(recursive: true);
    }
}
