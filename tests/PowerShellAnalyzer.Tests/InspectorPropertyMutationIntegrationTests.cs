using System.Management.Automation;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class InspectorPropertyMutationIntegrationTests
{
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

        while (await reader.ReadAsync(timeout.Token) is not DebuggerStoppedEvent)
        {
        }
        await session.SetInspectablePropertyAsync(target, "Count", 9, timeout.Token);
        var result = await session.EvaluatePausedWatchAsync(
            "$psaTarget.Count", 0, DebuggerWatchEvaluationMode.Automatic, timeout.Token);
        Assert.Equal(9, Assert.Single(result.OutputObjects));
        Assert.Equal(9, PSObject.AsPSObject(target).Properties["Count"].Value);
        Assert.False(reader.TryPeek(out _));
        await session.ResumeDebuggerAsync(DebugResumeActionKind.Continue, cancellationToken);
        await foreach (var _ in reader.ReadAllAsync(timeout.Token))
        {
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
