using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Application.Services;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class SourceLineBreakpointRuleIntegrationTests
{
    [Fact]
    public async Task CreatesFinalNativeStopAndTraceTogetherAndRejectsDuplicateOrStaleEdits()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var token = deadline.Token;
        var folder = Directory.CreateTempSubdirectory("psa-line-rule-");
        await using var session = new PowerShellSession("line-rule");
        await using var peer = new PowerShellSession("peer");
        try
        {
            var path = Path.Combine(folder.FullName, "Probe.ps1");
            const string script = "foreach ($reading in 1..3) {\n    \"reading:$reading\"\n}\n";
            await File.WriteAllTextAsync(path, script, token);
            var context = Assert.IsAssignableFrom<BreakpointEditContext>(session.CaptureBreakpointEditContext(null));
            var stopRule = new EditorLineBreakpointRule("$reading -eq 2", new(BreakpointHitMode.Exactly, 2));
            var traceRule = new EditorLineBreakpointRule(Tracepoint: new("Read sensor", ["reading"]));
            Assert.Null(await peer.TryAddConfiguredLineBreakpointAsync(path, 2, stopRule, context, cancellationToken: token));
            await Assert.ThrowsAsync<InvalidOperationException>(() => session.TryAddConfiguredLineBreakpointAsync(path, 2,
                new("Write-Output 2"), context, cancellationToken: token));
            Assert.Empty(session.GetBreakpointSnapshot());
            Assert.Empty(session.NativeRunspace.Debugger.GetBreakpoints());

            var stop = Assert.IsType<BreakpointInfo>(await session.TryAddConfiguredLineBreakpointAsync(path, 2, stopRule, context, cancellationToken: token));
            var trace = Assert.IsType<BreakpointInfo>(await session.TryAddConfiguredLineBreakpointAsync(path, 2, traceRule, context, cancellationToken: token));
            Assert.Equal("$reading -eq 2", stop.Condition);
            Assert.Equal(stopRule.HitFilter, stop.HitFilter);
            Assert.Equal("Read sensor", trace.Tracepoint!.Message);
            Assert.NotEqual(stop.Id, trace.Id);
            Assert.Null(await session.TryAddConfiguredLineBreakpointAsync(path, 2, stopRule, context, cancellationToken: token));
            Assert.Null(await session.TryAddConfiguredLineBreakpointAsync(path, 2, traceRule, context, cancellationToken: token));
            Assert.True(await session.TryEditConfiguredLineBreakpointAsync(trace,
                new(Tracepoint: new("Reading at this statement", ["reading"])), context, token));
            Assert.False(await session.TryEditConfiguredLineBreakpointAsync(trace, traceRule, context, token));
            Assert.False(await session.TryEditConfiguredLineBreakpointAsync(stop, traceRule, context, token));

            var events = await session.ExecuteAsync(new ExecutionRequest($"& '{path.Replace("'", "''", StringComparison.Ordinal)}'", ExecutionKind.File)
                { SourcePath = path, ExpectedSavedFileText = script }, token);
            var traces = new List<TracepointHit>();
            DebugStopInfo? actualStop = null;
            ExecutionSummary? summary = null;
            await foreach (var item in events.ReadAllAsync(token))
            {
                if (item is TracepointHitEvent logged) traces.Add(logged.Hit);
                if (item is DebuggerStoppedEvent paused)
                {
                    Assert.Null(actualStop);
                    actualStop = paused.StopInfo;
                    Assert.Equal(2, actualStop.Line);
                    Assert.Equal(stop.Id, Assert.Single(actualStop.Breakpoints).Id);
                    Assert.Equal(2, traces.Count);
                    Assert.Null(await session.TryAddConfiguredLineBreakpointAsync(path, 1, stopRule, context, cancellationToken: token));
                    Assert.True(await session.TryResumeDebuggerAsync(DebugResumeActionKind.Continue, actualStop.StopId, token));
                }
                if (item is ExecutionCompletedEvent completed) summary = completed.Summary;
            }
            Assert.NotNull(actualStop);
            Assert.Equal(new[] { "1", "2", "3" }, traces.Select(hit => Assert.Single(hit.Values).DisplayValue));
            Assert.All(traces, hit =>
            {
                Assert.Equal(trace.Id, hit.BreakpointId);
                Assert.Equal("Reading at this statement", hit.Message);
            });
            Assert.Equal(new object[] { "reading:1", "reading:2", "reading:3" }, Assert.IsType<ExecutionSummary>(summary).OutputObjects);
            Assert.Empty(peer.GetBreakpointSnapshot());

            _ = await session.GetPromptTextAsync(token);
            var after = Assert.IsAssignableFrom<BreakpointEditContext>(session.CaptureBreakpointEditContext(null));
            Assert.True(await session.TrySetLineBreakpointTracepointAsync(trace.Id, null, after, token));
            Assert.Equal(stop.Id, Assert.Single(session.GetBreakpointSnapshot()).Id);
        }
        finally
        {
            await session.StopAsync().WaitAsync(TimeSpan.FromSeconds(5));
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task PrivateLaunchHonorsBothVerifiedRulesOnTheSameStatement()
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(15));
        var token = deadline.Token;
        var folder = Directory.CreateTempSubdirectory("psa-private-mixed-rules-");
        try
        {
            var path = Path.Combine(folder.FullName, "Mixed.ps1");
            const string source = "foreach ($reading in 1..3) {\n    \"reading:$reading\"\n}\n";
            await File.WriteAllTextAsync(path, source, token);
            var launcher = new OwnedScriptDebugLauncher(new ObjectInspectionService());
            await using var invocation = await launcher.LaunchAsync(path, source,
                [new(2, new(BreakpointHitMode.Exactly, 2), "$reading -eq 2"), new(2, Tracepoint: new("private", ["reading"]))], token);
            var stops = new List<DebugStopInfo>();
            var hits = new List<TracepointHit>();
            await foreach (var item in invocation.Events.ReadAllAsync(token))
            {
                if (item is TracepointHitEvent logged) hits.Add(logged.Hit);
                if (item is DebuggerStoppedEvent paused)
                {
                    var stop = paused.StopInfo;
                    stops.Add(stop);
                    Assert.True(await invocation.TryResumeAsync(stop.StopId, DebugResumeActionKind.Continue).WaitAsync(token));
                }
                if (item is ExecutionCompletedEvent complete)
                {
                    Assert.Null(complete.Summary.DebugSourceError);
                    Assert.Empty(complete.Summary.Errors);
                }
            }
            Assert.Equal(new[] { 1, 2 }, stops.Select(stop => stop.Line));
            Assert.True(stops[1].WasOwnedScriptBreakpoint);
            Assert.Equal(2, Assert.Single(stops[1].Breakpoints).HitCount);
            Assert.Equal(new[] { "1", "2", "3" }, hits.Select(hit => Assert.Single(hit.Values).DisplayValue));
        }
        finally { folder.Delete(recursive: true); }
    }
}
