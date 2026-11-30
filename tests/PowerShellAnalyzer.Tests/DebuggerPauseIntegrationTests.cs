using System.Collections.Concurrent;
using System.Threading.Channels;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class DebuggerPauseIntegrationTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PauseWaitsForTheNextStatementInTheSelectedInvocationAndCanContinue(bool saved)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        var token = timeout.Token;
        using var gate = new DebuggerPauseTestGate();
        await using var session = new PowerShellSession("pause-target");
        await using var other = new PowerShellSession("pause-peer");
        var source = $"$reading = 42\n{gate.Call}\n$reading += 1\n$reading\n";
        var directory = Directory.CreateTempSubdirectory("psa-debug-pause-");
        try
        {
            var path = Path.Combine(directory.FullName, "pause.ps1");
            if (saved)
            {
                await File.WriteAllTextAsync(path, source, token);
            }

            Assert.False(await session.RequestDebuggerPauseAsync(token));
            var request = saved ? new ExecutionRequest($"& '{path}'", ExecutionKind.File, "pause.ps1")
            {
                SourcePath = path,
                ExpectedSavedFileText = source
            } : new ExecutionRequest(source);
            var events = await session.ExecuteAsync(request, token);
            await gate.Entered.WaitAsync(token);
            var firstStop = ReadStopAsync(events, token);
            Assert.True(await session.RequestDebuggerPauseAsync(token));
            Assert.False(await session.RequestDebuggerPauseAsync(token));
            Assert.False(firstStop.IsCompleted);

            var peerEvents = await other.ExecuteAsync(new ExecutionRequest("'peer remains independent'"), token);
            Assert.Contains("peer remains independent", (await ReadCompletionAsync(peerEvents, token)).OutputObjects);
            Assert.False(firstStop.IsCompleted);

            gate.Release();
            var stop = await firstStop;
            Assert.True(stop.WasPauseRequested);
            Assert.Equal(saved ? path : string.Empty, stop.ScriptPath);
            Assert.Equal(saved ? 3 : 5, stop.Line);
            Assert.Equal(Enumerable.Range(0, stop.CallStack.Count), stop.CallStack.Select(frame => frame.Index));
            Assert.False(stop.CallStack[stop.ActiveFrameIndex].IsHostInfrastructure);
            Assert.Equal(saved ? 2 : 1, stop.CallStack.Count(frame => frame.IsHostInfrastructure));
            if (saved)
            {
                Assert.Equal(42, Assert.Single(stop.Locals, local => local.Name == "reading").RawValue);
            }
            Assert.Empty(stop.Breakpoints);
            Assert.False(await session.RequestDebuggerPauseAsync(token));

            var evaluated = await session.ExecuteDebuggerCommandAsync("$reading", stop.ActiveFrameIndex, token);
            Assert.True(evaluated.DebugStopInfo?.WasPauseRequested);
            Assert.Equal(42, Assert.Single(evaluated.OutputObjects));
            await session.ResumeDebuggerAsync(DebugResumeActionKind.Continue, token);
            var summary = await ReadCompletionAsync(events, token);
            Assert.False(summary.WasStopped);
            Assert.Empty(summary.Errors);
            Assert.Equal(43, Assert.Single(summary.OutputObjects));

            events = await session.ExecuteAsync(new ExecutionRequest("'next invocation'"), token);
            Assert.Contains("next invocation", (await ReadCompletionAsync(events, token)).OutputObjects);
        }
        finally
        {
            gate.Release();
            directory.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PendingPauseClearsWhenPipelineFinishesOrIsStopped(bool stopExecution)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        var token = timeout.Token;
        using var gate = new DebuggerPauseTestGate();
        await using var session = new PowerShellSession("pause-cleanup");
        // The asynchronous SDK stop may race the return from the blocked call.
        // A cancellable tail ensures the assertion does not depend on the scheduler winning that race.
        var source = stopExecution ? $"{gate.Call}\nStart-Sleep -Seconds 30\n'not reached'" : gate.Call;
        var events = await session.ExecuteAsync(new ExecutionRequest(source), token);
        try
        {
            await gate.Entered.WaitAsync(token);
            Assert.True(await session.RequestDebuggerPauseAsync(token));
            if (stopExecution)
            {
                var stopping = session.StopAsync(token);
                gate.Release();
                await stopping;
            }
            else
            {
                gate.Release();
            }

            var summary = await ReadCompletionAsync(events, token);
            Assert.Equal(stopExecution, summary.WasStopped);
            Assert.DoesNotContain("not reached", summary.OutputObjects);
            Assert.Empty(summary.Errors);
            Assert.False(await session.RequestDebuggerPauseAsync(token));
            events = await session.ExecuteAsync(new ExecutionRequest("'unpaused'"), token);
            Assert.Contains("unpaused", (await ReadCompletionAsync(events, token)).OutputObjects);
        }
        finally
        {
            gate.Release();
        }
    }

    private static async Task<DebugStopInfo> ReadStopAsync(ChannelReader<SessionEvent> reader, CancellationToken token)
    {
        await foreach (var item in reader.ReadAllAsync(token))
        {
            if (item is DebuggerStoppedEvent stopped)
            {
                return stopped.StopInfo;
            }
            if (item is ExecutionCompletedEvent finished)
            {
                throw new InvalidOperationException($"Execution completed without a debugger stop: {string.Join("; ", finished.Summary.Errors)}");
            }
        }
        throw new InvalidOperationException("Execution did not report a debugger stop.");
    }

    private static async Task<ExecutionSummary> ReadCompletionAsync(ChannelReader<SessionEvent> reader, CancellationToken token)
    {
        await foreach (var item in reader.ReadAllAsync(token))
        {
            Assert.IsNotType<DebuggerStoppedEvent>(item);
            if (item is ExecutionCompletedEvent complete)
            {
                return complete.Summary;
            }
        }
        throw new InvalidOperationException("Execution did not report completion.");
    }
}

public sealed class DebuggerPauseTestGate : IDisposable
{
    private static readonly ConcurrentDictionary<string, DebuggerPauseTestGate> Gates = new();
    private readonly string _id = Guid.NewGuid().ToString("N");
    private readonly TaskCompletionSource _entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public DebuggerPauseTestGate() => Gates.TryAdd(_id, this);

    public Task Entered => _entered.Task;

    public string Call => $"[PowerShellAnalyzer.Tests.DebuggerPauseTestGate]::Block('{_id}')";

    public static void Block(string id)
    {
        var gate = Gates[id];
        gate._entered.TrySetResult();
        gate._release.Task.WaitAsync(TimeSpan.FromSeconds(15)).GetAwaiter().GetResult();
    }

    public void Release() => _release.TrySetResult();

    public void Dispose()
    {
        Release();
        Gates.TryRemove(_id, out _);
    }
}
