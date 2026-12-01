using System.Threading.Channels;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class DebuggerConsoleIntegrationTests
{
    [Theory]
    [InlineData(false, "leaf-value")]
    [InlineData(true, "caller-value")]
    public async Task InterruptTargetsOnlyTheExactEvaluationAndKeepsPartialOutput(bool selectCaller, string expected)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        var token = timeout.Token;
        using var gate = new DebuggerPauseTestGate();
        await using var session = new PowerShellSession("debug-console-interrupt");
        var (reader, stop) = await StartStoppedAsync(session, token);
        var index = selectCaller ? GetCallerFrame(stop).Index : stop.ActiveFrameIndex;
        var request = new DebuggerConsoleRequest(Guid.NewGuid(), stop.StopId, index,
            $"$sharedValue; {gate.Call}; Microsoft.PowerShell.Utility\\Start-Sleep -Seconds 15; 'must-not-run'");
        var command = session.TryExecuteDebuggerCommandAsync(request, token);
        try
        {
            var started = await ReadUntilAsync<DebuggerCommandStartedEvent>(reader, token);
            Assert.Equal(request, started.Request);
            Assert.True(started.CanInterrupt);
            await gate.Entered.WaitAsync(TimeSpan.FromSeconds(4), token);
            Assert.False(await session.TryInterruptDebuggerConsoleCommandAsync(stop.StopId + 1, request.SubmissionId));
            Assert.False(await session.TryInterruptDebuggerConsoleCommandAsync(stop.StopId, Guid.NewGuid()));
            Assert.False(await session.TryResumeDebuggerAsync(DebugResumeActionKind.StepOver, stop.StopId, token));
            Assert.Null(await session.TryEvaluateInterruptibleWatchAsync(stop.StopId, "99", index, Guid.NewGuid(), token));
            Assert.False(await session.TryExecuteDebuggerCommandAsync(request with { SubmissionId = Guid.NewGuid() }, token));
            Assert.True(await session.TryInterruptDebuggerConsoleCommandAsync(stop.StopId, request.SubmissionId));
            Assert.False(command.IsCompleted);
            Assert.False(await session.TryResumeDebuggerAsync(DebugResumeActionKind.Continue, stop.StopId, token));
        }
        finally
        {
            gate.Release();
        }

        Assert.True(await command.WaitAsync(TimeSpan.FromSeconds(4), token));
        var output = Assert.IsType<OutputReceivedEvent>(await reader.ReadAsync(token));
        Assert.Equal(expected, output.Value);
        Assert.True(output.WriteToTranscript);
        var completed = await ReadUntilAsync<DebuggerCommandCompletedEvent>(reader, token);
        Assert.Equal(request.SubmissionId, completed.SubmissionId);
        var summary = Assert.IsType<ExecutionSummary>(completed.Summary);
        Assert.True(summary.WasStopped);
        Assert.Empty(summary.Errors);
        Assert.Equal(expected, Assert.Single(summary.OutputObjects));
        Assert.Null(summary.DebuggerResumeAction);
        Assert.Equal(stop.StopId, summary.DebugStopInfo?.StopId);
        Assert.Equal(stop.Line, summary.DebugStopInfo?.Line);
        Assert.False(await session.TryInterruptDebuggerConsoleCommandAsync(stop.StopId, request.SubmissionId));
        Assert.True(await session.TryResumeDebuggerAsync(DebugResumeActionKind.Continue, stop.StopId, token));
        var script = await ReadUntilAsync<ExecutionCompletedEvent>(reader, token);
        Assert.False(script.Summary.WasStopped);
        Assert.Empty(script.Summary.Errors);
        Assert.Contains("after", script.Summary.OutputObjects);
    }

    [Fact]
    public async Task DisposingTheControllerInterruptsItsLocalConsoleEvaluationBeforeClosingTheStop()
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(12));
        var token = timeout.Token;
        await using var session = new PowerShellSession("debug-console-close");
        var (reader, stop) = await StartStoppedAsync(session, token);
        var command = session.TryExecuteDebuggerCommandAsync(new DebuggerConsoleRequest(Guid.NewGuid(),
            stop.StopId, stop.ActiveFrameIndex,
            "$Host.UI.WriteLine('console-started'); Microsoft.PowerShell.Utility\\Start-Sleep -Seconds 30; 'must-not-run'"), token);
        var started = await ReadUntilAsync<DebuggerCommandStartedEvent>(reader, token);
        Assert.True(started.CanInterrupt);
        var marker = await ReadUntilAsync<ConsoleTextReceivedEvent>(reader, token);
        Assert.Equal("console-started", marker.Text);

        await session.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(4), token);
        Assert.True(await command.WaitAsync(token));
        var result = await ReadUntilAsync<DebuggerCommandCompletedEvent>(reader, token);
        Assert.True(result.Summary?.WasStopped);
        Assert.DoesNotContain("must-not-run", result.Summary!.OutputObjects);
    }

    [Theory]
    [InlineData("c", false, DebugResumeActionKind.Continue, 0)]
    [InlineData("continue", true, DebugResumeActionKind.Continue, 0)]
    [InlineData("s", false, DebugResumeActionKind.StepInto, 1)]
    [InlineData(" StEpInTo ", true, DebugResumeActionKind.StepInto, 1)]
    [InlineData("v", true, DebugResumeActionKind.StepOver, 8)]
    [InlineData("stepOver", false, DebugResumeActionKind.StepOver, 8)]
    [InlineData("o", false, DebugResumeActionKind.StepOut, 14)]
    [InlineData("stepOut", true, DebugResumeActionKind.StepOut, 14)]
    [InlineData("q", true, DebugResumeActionKind.Stop, 0)]
    [InlineData("quit", false, DebugResumeActionKind.Stop, 0)]
    [InlineData("exit", true, DebugResumeActionKind.Continue, 0)]
    public async Task NativeControlResumesTheActualStopRegardlessOfSelectedFrame(
        string commandText, bool selectCaller, DebugResumeActionKind action, int nextLine)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        var token = timeout.Token;
        await using var session = new PowerShellSession("debug-console-control");
        var (reader, stop) = await StartStoppedAsync(session, token);
        Assert.Equal(0, stop.ActiveFrameIndex);
        var frameIndex = selectCaller ? GetCallerFrame(stop).Index : stop.ActiveFrameIndex;

        var command = await session.ExecuteDebuggerCommandAsync(commandText, frameIndex, token);

        Assert.Equal(action, command.DebuggerResumeAction);
        Assert.Null(command.DebugStopInfo);
        Assert.Empty(command.Errors);
        Assert.Empty(command.OutputObjects);
        Assert.IsType<DebuggerCommandCompletedEvent>(await reader.ReadAsync(token));
        Assert.Equal(action, Assert.IsType<DebuggerResumedEvent>(await reader.ReadAsync(token)).Action);

        if (nextLine != 0)
        {
            var stepped = await ReadUntilAsync<DebuggerStoppedEvent>(reader, token);
            Assert.Equal(nextLine, stepped.StopInfo.Line);
            Assert.Empty(stepped.StopInfo.Breakpoints);
            await session.ResumeDebuggerAsync(DebugResumeActionKind.Continue, token);
        }

        var completed = await ReadUntilAsync<ExecutionCompletedEvent>(reader, token);
        Assert.Equal(action == DebugResumeActionKind.Stop, completed.Summary.WasStopped);
        Assert.Empty(completed.Summary.Errors);
        if (action == DebugResumeActionKind.Stop)
        {
            Assert.Equal(["before"], completed.Summary.OutputObjects);
            var next = await session.ExecuteAsync(new ExecutionRequest("'runspace-reused'"), token);
            Assert.Equal("runspace-reused", Assert.Single((await ReadUntilAsync<ExecutionCompletedEvent>(next, token)).Summary.OutputObjects));
        }
        else
        {
            Assert.Equal(["before", "nested-output", "leaf-tail", "caller-tail", "after"], completed.Summary.OutputObjects);
        }
    }

    [Fact]
    public async Task ControlLikeScriptStillEvaluatesInSelectedCaller()
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        var token = timeout.Token;
        await using var session = new PowerShellSession("debug-console-expression");
        var (reader, stop) = await StartStoppedAsync(session, token);
        var caller = GetCallerFrame(stop);
        Assert.True(caller.Index > stop.ActiveFrameIndex);

        var command = await session.ExecuteDebuggerCommandAsync("q 'ordinary argument'; $sharedValue", caller.Index, token);

        Assert.Null(command.DebuggerResumeAction);
        Assert.NotNull(command.DebugStopInfo);
        Assert.Empty(command.Errors);
        Assert.Equal(["ordinary argument", "caller-value"], command.OutputObjects);
        await ReadUntilAsync<DebuggerCommandCompletedEvent>(reader, token);
        Assert.False(reader.TryPeek(out _));
        await session.ResumeDebuggerAsync(DebugResumeActionKind.Continue, token);
        Assert.Equal(DebugResumeActionKind.Continue, Assert.IsType<DebuggerResumedEvent>(await reader.ReadAsync(token)).Action);
        await ReadUntilAsync<ExecutionCompletedEvent>(reader, token);
    }

    private static DebugCallStackFrameInfo GetCallerFrame(DebugStopInfo stop) =>
        Assert.Single(stop.CallStack, frame => frame.FunctionName == "Invoke-DebugConsoleCaller");

    private static async Task<(ChannelReader<SessionEvent> Reader, DebugStopInfo Stop)> StartStoppedAsync(
        PowerShellSession session, CancellationToken token)
    {
        var path = TestPaths.GetFixturePath("debug-console.ps1");
        Assert.NotNull(await session.ToggleLineBreakpointAsync(path, 7, cancellationToken: token));
        var escapedPath = path.Replace("'", "''", StringComparison.Ordinal);
        var reader = await session.ExecuteAsync(new ExecutionRequest(
            $"Set-Alias q Write-Output; & '{escapedPath}'", ExecutionKind.File, path, path), token);
        var initial = await ReadUntilAsync<DebuggerStoppedEvent>(reader, token);
        Assert.Equal(7, initial.StopInfo.Line);
        return (reader, initial.StopInfo);
    }

    private static async Task<T> ReadUntilAsync<T>(ChannelReader<SessionEvent> reader, CancellationToken token) where T : SessionEvent
    {
        await foreach (var item in reader.ReadAllAsync(token))
        {
            if (item is T matched)
            {
                return matched;
            }
        }

        throw new InvalidOperationException($"Execution ended without {typeof(T).Name}.");
    }
}
