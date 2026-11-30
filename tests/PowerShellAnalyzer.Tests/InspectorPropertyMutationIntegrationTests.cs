using System.Management.Automation;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class InspectorPropertyMutationIntegrationTests
{
    [Fact]
    public async Task ReadsTypeDataOnceInTheOwningRunspaceAndKeepsBreakpointsPrivate()
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(8));
        var token = deadline.Token;
        await using var first = new PowerShellSession("inspect-type-data-one");
        await using var second = new PowerShellSession("inspect-type-data-two");
        var target = new PSObject();
        target.TypeNames.Insert(0, "PSA.InspectFixture");

        await ConfigureAsync(first, "one");
        await ConfigureAsync(second, "two");
        var passive = Assert.IsType<ObjectInspectionSnapshot>(await first.InspectObjectAsync(target, false, null, 0, token));
        Assert.True(passive.HasDeferredReads);
        Assert.Equal(0, Assert.Single((await RunAsync(first, "$global:psaReadCount", token)).OutputObjects));

        var firstSnapshot = Assert.IsType<ObjectInspectionSnapshot>(
            await first.InspectObjectAsync(target, false, null, 0, token, evaluateDeferred: true));
        var secondSnapshot = Assert.IsType<ObjectInspectionSnapshot>(
            await second.InspectObjectAsync(target, false, null, 0, token, evaluateDeferred: true));
        Assert.Equal("one", Assert.Single(firstSnapshot.SummaryEntries, entry => entry.Name == "Owner").Value);
        Assert.Equal("one", Assert.Single(firstSnapshot.Tree[0].Children, entry => entry.Name == "Owner").DisplayValue);
        Assert.Equal("two", Assert.Single(secondSnapshot.SummaryEntries, entry => entry.Name == "Owner").Value);
        Assert.Equal(1, Assert.Single((await RunAsync(first, "$global:psaReadCount", token)).OutputObjects));
        Assert.Equal(1, Assert.Single((await RunAsync(second, "$global:psaReadCount", token)).OutputObjects));
        var hits = await RunAsync(first, "$global:psaReadBreakpointHits; (Get-PSBreakpoint | Select-Object -First 1).HitCount", token);
        Assert.Equal(new[] { 0, 0 }, hits.OutputObjects.Select(value =>
            Assert.IsType<int>(value is PSObject wrapper ? wrapper.BaseObject : value)));

        Task<ExecutionSummary> ConfigureAsync(PowerShellSession session, string label) => RunAsync(session, $$"""
            $global:psaReadCount = 0
            $global:psaReadBreakpointHits = 0
            function Get-PSAInspectorOwner { '{{label}}' }
            Update-TypeData -TypeName PSA.InspectFixture -MemberType ScriptProperty -MemberName Owner -Value {
                $global:psaReadCount++
                Get-PSAInspectorOwner
            } -Force
            $null = Set-PSBreakpoint -Command Get-PSAInspectorOwner -Action {
                $global:psaReadBreakpointHits++
                break
            }
            """, token);
    }

    [Fact]
    public async Task ReadsPrivatelyAtTheActiveStopAfterDebugConsoleRefreshAndRejectsExpiredStops()
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(8));
        var token = deadline.Token;
        await using var session = new PowerShellSession("inspect-pause");
        var target = Assert.Single((await RunAsync(session, """
            $psaTarget = [pscustomobject]@{ Stored = 7 }
            $psaTarget | Add-Member ScriptProperty Owner { $Host.UI.WriteLine('inspector-private'); $this.Stored + 2 }
            $psaTarget
            """, token)).OutputObjects)!;
        var path = TestPaths.GetFixturePath("debug-script.ps1");
        Assert.NotNull(await session.ToggleLineBreakpointAsync(path, line: 6, cancellationToken: token));
        var reader = await session.ExecuteAsync(new ExecutionRequest($"& '{path.Replace("'", "''")}'", ExecutionKind.File, path, path), token);
        DebuggerStoppedEvent? pause = null;
        while (pause is null)
        {
            pause = await reader.ReadAsync(token) as DebuggerStoppedEvent;
        }

        var stop = pause.StopInfo;
        var caller = await session.InspectObjectAsync(target, false, stop, stop.ActiveFrameIndex + 1, token);
        Assert.NotNull(caller);
        Assert.True(caller.IsPreview);
        Assert.DoesNotContain(caller.SummaryEntries, entry => entry.Name == "Owner");
        var requestedPreview = await session.InspectObjectAsync(target, true, stop, stop.ActiveFrameIndex, token, evaluateDeferred: true);
        Assert.NotNull(requestedPreview);
        Assert.True(requestedPreview.IsPreview);
        Assert.All(requestedPreview.SummaryEntries, entry => Assert.False(entry.IsWritable));
        Assert.DoesNotContain(requestedPreview.SummaryEntries, entry => entry.Name == "Owner");
        await session.ExecuteDebuggerCommandAsync("$null = 1", cancellationToken: token);
        // The command reply can arrive before its events have passed through the projector.
        while (await reader.ReadAsync(token) is not DebuggerCommandCompletedEvent)
        {
        }

        var active = await session.InspectObjectAsync(target, false, stop, stop.ActiveFrameIndex, token, evaluateDeferred: true);
        Assert.NotNull(active);
        Assert.False(active.IsPreview);
        Assert.Equal("9", Assert.Single(active.SummaryEntries, entry => entry.Name == "Owner").Value);
        Assert.False(reader.TryPeek(out _));

        await session.ResumeDebuggerAsync(DebugResumeActionKind.Continue, token);
        await foreach (var _ in reader.ReadAllAsync(token))
        {
        }
        Assert.Null(await session.InspectObjectAsync(target, false, stop, stop.ActiveFrameIndex, token));
    }

    [Fact]
    public async Task WritesAScriptPropertyInItsOwningRunspace()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var session = new PowerShellSession("inspector-property-write");
        await using var other = new PowerShellSession("other-runspace");
        var setup = await RunAsync(session, """
            $global:psaInspectorWrites = 0
            $psaTarget = [pscustomobject]@{ Stored = 5 }
            $psaTarget | Add-Member -MemberType ScriptProperty -Name Value -Value { $this.Stored } -SecondValue {
                $this.Stored = [int]$args[0] * 2
                $global:psaInspectorWrites++
            }
            $psaTarget
            """, cancellationToken);
        var target = Assert.Single(setup.OutputObjects)!;

        await session.SetInspectablePropertyAsync(target, "Value", 6, cancellationToken);
        var result = await RunAsync(session, "$psaTarget.Stored; $global:psaInspectorWrites", cancellationToken);
        Assert.Equal(new object?[] { 12, 1 }, result.OutputObjects.ToArray());
        var isolated = await RunAsync(other, "$null -eq $global:psaInspectorWrites", cancellationToken);
        Assert.Equal(true, Assert.Single(isolated.OutputObjects));
    }

    [Fact]
    public async Task WhilePausedWritesThroughTheDebuggerQueueWithoutResuming()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var session = new PowerShellSession("inspector-paused-write");
        var setup = await RunAsync(session, "$psaTarget = [pscustomobject]@{ Count = 5 }; $psaTarget", cancellationToken);
        var target = Assert.Single(setup.OutputObjects)!;
        var path = TestPaths.GetFixturePath("debug-script.ps1");
        Assert.NotNull(await session.ToggleLineBreakpointAsync(path, line: 6, cancellationToken: cancellationToken));
        var escapedPath = path.Replace("'", "''", StringComparison.Ordinal);
        var reader = await session.ExecuteAsync(new ExecutionRequest($"& '{escapedPath}'", ExecutionKind.File, path, path), cancellationToken);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));

        DebuggerStoppedEvent? pause = null;
        while (pause is null)
        {
            pause = await reader.ReadAsync(timeout.Token) as DebuggerStoppedEvent;
        }
        var stop = pause.StopInfo;
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            session.SetInspectablePropertyAsync(target, "Count", 22, timeout.Token, stop, stop.ActiveFrameIndex + 1));
        await session.SetInspectablePropertyAsync(target, "Count", 9, timeout.Token, stop, stop.ActiveFrameIndex);
        var result = await session.EvaluatePausedWatchAsync(
            "$psaTarget.Count", 0, DebuggerWatchEvaluationMode.Automatic, timeout.Token);
        Assert.Equal(9, Assert.Single(result.OutputObjects));
        Assert.Equal(9, PSObject.AsPSObject(target).Properties["Count"].Value);
        Assert.False(reader.TryPeek(out _));
        await session.ResumeDebuggerAsync(DebugResumeActionKind.Continue, cancellationToken);
        await foreach (var _ in reader.ReadAllAsync(timeout.Token))
        {
        }
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            session.SetInspectablePropertyAsync(target, "Count", 22, timeout.Token, stop, stop.ActiveFrameIndex));
        Assert.Equal(9, PSObject.AsPSObject(target).Properties["Count"].Value);
    }

    [Fact]
    public async Task QueuedPropertyWriteDoesNotStartAfterResumeIsAccepted()
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(12));
        var token = deadline.Token;
        using var barrier = new PipelineTestBarrier();
        await using var session = new PowerShellSession("inspector-resume-queue");
        var target = new PSObject();
        target.Properties.Add(new PSNoteProperty("Count", 5));
        var path = TestPaths.GetFixturePath("debug-script.ps1");
        Assert.NotNull(await session.ToggleLineBreakpointAsync(path, 6, cancellationToken: token));
        var reader = await session.ExecuteAsync(new ExecutionRequest($"& '{path.Replace("'", "''")}'", ExecutionKind.File, path, path), token);
        DebuggerStoppedEvent? pause = null;
        while (pause is null)
        {
            pause = await reader.ReadAsync(token) as DebuggerStoppedEvent;
        }

        var stop = pause.StopInfo;
        try
        {
            var command = session.ExecuteDebuggerCommandAsync(barrier.WaitScript, stop.ActiveFrameIndex, token);
            await barrier.WaitUntilReachedAsync(token);
            var queued = session.SetInspectablePropertyAsync(target, "Count", 9, token, stop, stop.ActiveFrameIndex);
            Assert.False(queued.IsCompleted);
            await session.ResumeDebuggerAsync(DebugResumeActionKind.Continue, token);
            barrier.Release();
            await command.WaitAsync(token);
            await Assert.ThrowsAsync<InvalidOperationException>(() => queued.WaitAsync(token));
            await foreach (var _ in reader.ReadAllAsync(token))
            {
            }
            Assert.Equal(5, target.Properties["Count"].Value);
        }
        finally
        {
            barrier.Release();
        }
    }

    private static async Task<ExecutionSummary> RunAsync(PowerShellSession session, string command, CancellationToken cancellationToken)
    {
        var reader = await session.ExecuteAsync(new ExecutionRequest(command), cancellationToken);
        await foreach (var item in reader.ReadAllAsync(cancellationToken))
        {
            if (item is ExecutionCompletedEvent completed)
            {
                Assert.Empty(completed.Summary.Errors);
                return completed.Summary;
            }
        }
        throw new InvalidOperationException("Missing execution summary.");
    }
}
