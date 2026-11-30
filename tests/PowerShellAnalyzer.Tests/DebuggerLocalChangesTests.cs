using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class DebuggerLocalChangesTests
{
    internal static readonly string ScriptPath = TestPaths.GetFixturePath("debugger-locals-changes.ps1");
    internal const int BeforeSample = 7;
    internal const int AfterSample = 12;

    [Fact]
    public async Task ComparesOnlyCapturedScalarsInTheSameInvocationAcrossRealStops()
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        var ct = timeout.Token;
        await using var session = new PowerShellSession("local-change-tracking");
        Assert.NotNull(await session.ToggleLineBreakpointAsync(ScriptPath, BeforeSample, cancellationToken: ct));
        Assert.NotNull(await session.ToggleLineBreakpointAsync(ScriptPath, AfterSample, cancellationToken: ct));

        var invocation = $"& '{ScriptPath.Replace("'", "''", StringComparison.Ordinal)}'";
        var request = new ExecutionRequest(invocation, ExecutionKind.File, ScriptPath, ScriptPath);
        var events = await session.ExecuteAsync(request, ct);

        var first = await NextStopAsync();
        Assert.Equal((BeforeSample, "Warming up: 1/1"), (first.Line, Local(first.Locals, "aReading").DisplayValue));
        Assert.All(first.Locals, static local => Assert.Null(local.Change));
        var trap = Assert.IsType<DebuggerDataTipTrap>(Local(first.Locals, "cSensor").RawValue);

        var nested = await ContinueToStopAsync();
        Assert.Equal((BeforeSample, "Warming up: 1/0"), (nested.Line, Local(nested.Locals, "aReading").DisplayValue));
        Assert.Null(Local(nested.Locals, "aReading").Change);
        var caller = Caller(nested);
        Assert.NotEqual(first.ActiveFrameIndex, caller.Index);
        AssertChanges(caller.Locals, depth: 1);
        Assert.Equal(0, trap.Calls);

        var leafAfter = await ContinueToStopAsync();
        Assert.Equal(AfterSample, leafAfter.Line);
        AssertChanges(leafAfter.Locals, depth: 0);
        Assert.Null(Local(Caller(leafAfter).Locals, "aReading").Change);

        var refreshed = await session.ExecuteDebuggerCommandAsync("4 + 7", leafAfter.ActiveFrameIndex, ct);
        Assert.Empty(refreshed.Errors);
        AssertChanges(Assert.IsType<DebugStopInfo>(refreshed.DebugStopInfo).Locals, depth: 0);

        var back = await ContinueToStopAsync();
        Assert.Equal((AfterSample, "Online: 1/1"), (back.Line, Local(back.Locals, "aReading").DisplayValue));
        Assert.Null(Local(back.Locals, "aReading").Change);
        var repeatedCall = await ContinueToStopAsync();
        Assert.Equal((BeforeSample, "Warming up: 2/1"), (repeatedCall.Line, Local(repeatedCall.Locals, "aReading").DisplayValue));
        Assert.Null(Local(repeatedCall.Locals, "aReading").Change);
        await StopAndDrainAsync();

        events = await session.ExecuteAsync(request, ct);
        Assert.All((await NextStopAsync()).Locals, static local => Assert.Null(local.Change));
        await StopAndDrainAsync();
        Assert.Equal(0, trap.Calls);

        async Task<DebugStopInfo> NextStopAsync()
        {
            while (await events.WaitToReadAsync(ct))
            {
                while (events.TryRead(out var item))
                {
                    if (item is DebuggerStoppedEvent stopped)
                    {
                        return stopped.StopInfo;
                    }
                    Assert.False(item is ErrorReceivedEvent, $"Unexpected debuggee error: {item}");
                }
            }
            throw new InvalidOperationException("Execution ended before the expected breakpoint.");
        }

        async Task<DebugStopInfo> ContinueToStopAsync()
        {
            await session.ResumeDebuggerAsync(DebugResumeActionKind.Continue, ct);
            return await NextStopAsync();
        }

        async Task StopAndDrainAsync()
        {
            await session.ResumeDebuggerAsync(DebugResumeActionKind.Stop, ct);
            await foreach (var item in events.ReadAllAsync(ct))
            {
                Assert.False(item is ErrorReceivedEvent, $"Unexpected debuggee error: {item}");
            }
        }
    }

    private static DebugCallStackFrameInfo Caller(DebugStopInfo stop) => Assert.Single(stop.CallStack,
        frame => frame.Index > stop.ActiveFrameIndex && frame.FunctionName == "Invoke-SensorCheck");

    private static DebugVariableInfo Local(IReadOnlyList<DebugVariableInfo> locals, string name) =>
        Assert.Single(locals, local => local.Name == name);

    private static void AssertChanges(IReadOnlyList<DebugVariableInfo> locals, int depth)
    {
        var reading = Local(locals, "aReading");
        Assert.Equal($"Online: 1/{depth}", reading.DisplayValue);
        Assert.Equal(new DebugVariableChange("System.String", $"Warming up: 1/{depth}"), reading.Change);
        Assert.Equal(new DebugVariableChange("System.Int32", "1"), Local(locals, "dStatus").Change);
        Assert.Equal(new DebugVariableChange(null, null), Local(locals, "eSignal").Change);
        Assert.Null(Local(locals, "bLimit").Change);
        Assert.Null(Local(locals, "cSensor").Change);
    }
}
