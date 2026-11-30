using System.Management.Automation;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class BreakpointHitFilterIntegrationTests
{
    [Theory]
    [InlineData(BreakpointHitMode.Exactly, new int[] { 2 })]
    [InlineData(BreakpointHitMode.AtLeast, new int[] { 2, 3, 4, 5 })]
    [InlineData(BreakpointHitMode.Multiple, new int[] { 2, 4 })]
    public async Task StopsOnMatchingNativeHitsWithoutLosingSkippedHits(BreakpointHitMode mode, int[] expectedHits)
    {
        using var timeout = CreateTimeout();
        var token = timeout.Token;
        using var script = new HitScript();
        await using var session = new PowerShellSession("hit-filter");
        var filter = new BreakpointHitFilter(mode, 2);
        var breakpoint = await session.AddLineBreakpointAsync(script.Path, HitScript.TargetLine, token);
        Assert.True(await session.SetLineBreakpointPolicyAsync(breakpoint.Id, null, filter, token));

        var run = await RunAsync(session, script.Request(), token);

        AssertStops(run.Stops, breakpoint, filter, HitScript.TargetLine, expectedHits);
        Assert.Equal(new[] { 1, 2, 3, 4, 5 }, run.Summary.OutputObjects.Select(value => Assert.IsType<int>(ScalarValue(value))));
        var snapshot = Assert.Single(session.GetBreakpointSnapshot());
        Assert.Equal(5, snapshot.HitCount);
        Assert.Equal(filter, snapshot.HitFilter);
        Assert.True(snapshot.IsWorkspaceOwned);
        Assert.False(snapshot.HasCustomAction);
    }

    [Theory]
    [InlineData(BreakpointHitMode.Exactly, "2", new int[] { })]
    [InlineData(BreakpointHitMode.AtLeast, "2,3,4,5", new int[] { 4 })]
    [InlineData(BreakpointHitMode.Multiple, "2,4", new int[] { 4 })]
    public async Task HitGateShortCircuitsTheConditionAndBothMustMatch(
        BreakpointHitMode mode, string expectedConditionVisits, int[] expectedHits)
    {
        using var timeout = CreateTimeout();
        var token = timeout.Token;
        using var script = new HitScript("""
            $global:psaHitFilterConditionVisits = @()
            foreach ($item in 1..5) {
                $item
            }
            $global:psaHitFilterConditionVisits -join ','
            """);
        await using var session = new PowerShellSession("hit-filter-condition");
        var filter = new BreakpointHitFilter(mode, 2);
        var breakpoint = await session.AddLineBreakpointAsync(script.Path, line: 3, cancellationToken: token);
        const string condition = "$($global:psaHitFilterConditionVisits += $item; $item -eq 4)";
        Assert.True(await session.SetLineBreakpointPolicyAsync(breakpoint.Id, condition, filter, token));

        var run = await RunAsync(session, script.Request(), token);

        AssertStops(run.Stops, breakpoint, filter, line: 3, expectedHits);
        var output = run.Summary.OutputObjects;
        Assert.Equal(6, output.Count);
        Assert.Equal(new[] { 1, 2, 3, 4, 5 }, output.Take(5).Select(value => Assert.IsType<int>(ScalarValue(value))));
        Assert.Equal(expectedConditionVisits, Assert.IsType<string>(ScalarValue(output[5])));
        var snapshot = Assert.Single(session.GetBreakpointSnapshot());
        Assert.Equal(5, snapshot.HitCount);
        Assert.Equal(condition, snapshot.Condition);
    }

    [Fact]
    public async Task HitGateReadsTheNativeCountWhenTypeDataShadowsIt()
    {
        using var timeout = CreateTimeout();
        var token = timeout.Token;
        using var script = new HitScript();
        await using var session = new PowerShellSession("hit-filter-native-property");
        await RunAsync(session, new ExecutionRequest("""
            Update-TypeData -TypeName System.Management.Automation.LineBreakpoint -MemberType ScriptProperty -MemberName HitCount -Value { 999 } -Force
            """), token);
        var filter = new BreakpointHitFilter(BreakpointHitMode.Multiple, 2);
        var breakpoint = await session.AddLineBreakpointAsync(script.Path, HitScript.TargetLine, token);
        Assert.True(await session.SetLineBreakpointPolicyAsync(breakpoint.Id, null, filter, token));

        var run = await RunAsync(session, script.Request(), token);

        AssertStops(run.Stops, breakpoint, filter, HitScript.TargetLine, [2, 4]);
        Assert.Equal(5, Assert.Single(session.GetBreakpointSnapshot()).HitCount);
    }

    [Fact]
    public async Task IdleRunsAndAnUnchangedPolicyKeepTheCountButAChangedPolicyRestartsIt()
    {
        using var timeout = CreateTimeout();
        var token = timeout.Token;
        using var script = new HitScript();
        await using var session = new PowerShellSession("hit-filter-idle");
        var filter = new BreakpointHitFilter(BreakpointHitMode.Exactly, 2);
        var breakpoint = await session.AddLineBreakpointAsync(script.Path, HitScript.TargetLine, token);
        Assert.True(await session.SetLineBreakpointPolicyAsync(breakpoint.Id, "$item -gt 0", filter, token));
        AssertStops((await RunAsync(session, script.Request(), token)).Stops, breakpoint, filter, HitScript.TargetLine, [2]);
        var original = session.NativeRunspace.Debugger.GetBreakpoint(breakpoint.Id);

        Assert.True(await session.SetLineBreakpointPolicyAsync(breakpoint.Id, "  $item -gt 0  ", filter with { }, token));
        Assert.Same(original, session.NativeRunspace.Debugger.GetBreakpoint(breakpoint.Id));
        Assert.Equal(5, Assert.Single(session.GetBreakpointSnapshot()).HitCount);
        Assert.True(await session.SetBreakpointEnabledAsync(breakpoint.Id, false, token));
        Assert.Empty((await RunAsync(session, script.Request(), token)).Stops);
        Assert.Equal(5, Assert.Single(session.GetBreakpointSnapshot()).HitCount);
        Assert.True(await session.SetBreakpointEnabledAsync(breakpoint.Id, true, token));
        Assert.Empty((await RunAsync(session, script.Request(), token)).Stops);
        Assert.Equal(10, Assert.Single(session.GetBreakpointSnapshot()).HitCount);

        var changed = new BreakpointHitFilter(BreakpointHitMode.Multiple, 3);
        Assert.True(await session.SetLineBreakpointPolicyAsync(breakpoint.Id, "$item -gt 0", changed, token));
        Assert.NotSame(original, session.NativeRunspace.Debugger.GetBreakpoint(breakpoint.Id));
        var replacement = Assert.Single(session.GetBreakpointSnapshot());
        Assert.Equal(breakpoint.Id, replacement.Id);
        Assert.Equal(0, replacement.HitCount);
        Assert.Equal(changed, replacement.HitFilter);
        AssertStops((await RunAsync(session, script.Request(), token)).Stops, breakpoint, changed, HitScript.TargetLine, [3]);
    }

    [Fact]
    public async Task VerifiedSourceMismatchKeepsTheCountButDirtyRelocationAndRestorationRebindIt()
    {
        using var timeout = CreateTimeout();
        var token = timeout.Token;
        using var script = new HitScript();
        await using var session = new PowerShellSession("hit-filter-relocation");
        var filter = new BreakpointHitFilter(BreakpointHitMode.Exactly, 2);
        var breakpoint = await session.AddLineBreakpointAsync(script.Path, HitScript.TargetLine, token);
        Assert.True(await session.SetLineBreakpointPolicyAsync(breakpoint.Id, "$item -gt 0", filter, token));
        AssertStops((await RunAsync(session, script.Request(), token)).Stops, breakpoint, filter, HitScript.TargetLine, [2]);
        var original = session.NativeRunspace.Debugger.GetBreakpoint(breakpoint.Id);
        var movedLine = HitScript.TargetLine + 1;
        var movedTargets = new[] { new LineBreakpointTarget(breakpoint.Id, movedLine) };

        await File.WriteAllTextAsync(script.Path, "'changed on disk'", token);
        var rejected = await RunAsync(session, script.Request() with { LineBreakpointTargets = movedTargets }, token,
            expectSourceMismatch: true);
        Assert.Empty(rejected.Stops);
        Assert.Empty(rejected.Summary.OutputObjects);
        Assert.Same(original, session.NativeRunspace.Debugger.GetBreakpoint(breakpoint.Id));
        Assert.Equal(5, Assert.Single(session.GetBreakpointSnapshot()).HitCount);
        await File.WriteAllTextAsync(script.Path, script.Source, token);

        var dirty = await RunAsync(session, script.Request() with
        {
            ExpectedSavedFileText = null,
            FileTextOverride = "# inserted\n" + script.Source,
            LineBreakpointTargets = movedTargets
        }, token);
        AssertStops(dirty.Stops, breakpoint, filter, movedLine, [2]);
        var restored = Assert.Single(session.GetBreakpointSnapshot());
        Assert.Equal(breakpoint.Id, restored.Id);
        Assert.Equal(HitScript.TargetLine, restored.Line);
        Assert.Equal(0, restored.HitCount);
        Assert.Equal(filter, restored.HitFilter);
        Assert.Equal("$item -gt 0", restored.Condition);
        AssertStops((await RunAsync(session, script.Request(), token)).Stops, breakpoint, filter, HitScript.TargetLine, [2]);
    }

    // Hit policy does not depend on whether the capture keeps PowerShell's ETS wrapper.
    private static object? ScalarValue(object? value) => value is PSObject wrapper ? wrapper.BaseObject : value;

    private static void AssertStops(IReadOnlyList<DebugStopInfo> stops, BreakpointInfo breakpoint,
        BreakpointHitFilter filter, int line, int[] expectedHits)
    {
        Assert.Equal(expectedHits, stops.Select(stop =>
        {
            Assert.Equal((breakpoint.Path, line), (stop.ScriptPath, stop.Line));
            var hit = Assert.Single(stop.Breakpoints);
            Assert.Equal(breakpoint.Id, hit.Id);
            Assert.Equal(filter, hit.HitFilter);
            Assert.Contains(stop.Locals, local => local.Name == "item" && Equals(local.RawValue, hit.HitCount));
            return hit.HitCount;
        }));
    }

    private static async Task<(IReadOnlyList<DebugStopInfo> Stops, ExecutionSummary Summary)> RunAsync(
        PowerShellSession session, ExecutionRequest request, CancellationToken token, bool expectSourceMismatch = false)
    {
        var reader = await session.ExecuteAsync(request, token);
        var stops = new List<DebugStopInfo>();
        ExecutionSummary? summary = null;
        await foreach (var item in reader.ReadAllAsync(token))
        {
            if (item is DebuggerStoppedEvent stopped)
            {
                stops.Add(stopped.StopInfo);
                Assert.True(await session.TryResumeDebuggerAsync(DebugResumeActionKind.Continue, stopped.StopInfo.StopId, token));
            }
            else if (item is ExecutionCompletedEvent completed)
            {
                summary = completed.Summary;
            }
        }

        Assert.NotNull(summary);
        if (expectSourceMismatch)
        {
            Assert.Contains("changed on disk", summary.DebugSourceError);
        }
        else
        {
            Assert.Empty(summary.Errors);
            Assert.False(summary.WasStopped);
        }

        return (stops, summary);
    }

    private static CancellationTokenSource CreateTimeout()
    {
        var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        return timeout;
    }

    private sealed class HitScript : IDisposable
    {
        private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("psa-hit-filter-");
        public const int TargetLine = 2;

        public HitScript(string source = "foreach ($item in 1..5) {\n    $item\n}")
        {
            Source = source;
            Path = System.IO.Path.Combine(_directory.FullName, "hit-filter.ps1");
            File.WriteAllText(Path, Source);
        }

        public string Path { get; }
        public string Source { get; }

        public ExecutionRequest Request() => new(
            $"& '{Path.Replace("'", "''", StringComparison.Ordinal)}'", ExecutionKind.File, SourcePath: Path,
            StartInDebugger: true, ExpectedSavedFileText: Source);

        public void Dispose() => _directory.Delete(recursive: true);
    }
}
