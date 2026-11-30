using System.Threading.Channels;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class RunToCursorIntegrationTests
{
    internal const string Source = """
        $value = 1
        $value += 2
        # A comment is not a runnable target.
        $value += 3
        $value += 4
        function Invoke-CursorUnreached {
            'unreachable'
        }
        $value
        """;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RunsToVerifiedSourceWithoutPublishingAPersistentBreakpoint(bool inMemory)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(15));
        var token = deadline.Token;
        using var script = new Script(inMemory ? "'different on disk'" : Source);
        await using var session = new PowerShellSession("run-to-cursor");
        var reader = await session.ExecuteAsync(script.Request(inMemory), token);
        var first = await ReadToStopAsync(reader, token);
        Assert.Equal(1, first.Stop.Line);
        var request = new RunToCursorRequest(first.Stop.StopId, script.Path, Source, 5);
        Assert.Equal(RunToCursorResult.SourceChanged, await session.RunToCursorAsync(request with { SourceText = Source + "\n# edited" }, token));
        Assert.Equal(RunToCursorResult.SourceChanged, await session.RunToCursorAsync(request with { SourcePath = script.Path + ".other" }, token));
        Assert.Equal(RunToCursorResult.NotExecutable, await session.RunToCursorAsync(request with { Line = 3 }, token));
        Assert.Equal(RunToCursorResult.NotExecutable, await session.RunToCursorAsync(request with { Line = 1 }, token));
        Assert.Equal(RunToCursorResult.NotExecutable, await session.RunToCursorAsync(request with { Line = 8 }, token));
        Assert.Empty(session.GetBreakpointSnapshot());

        if (!inMemory)
        {
            // The engine is paused in the captured snapshot, not future bytes at this path.
            await File.WriteAllTextAsync(script.Path, "throw 'must not re-read source'", token);
        }

        Assert.Equal(RunToCursorResult.Started, await session.RunToCursorAsync(request, token));
        var target = await ReadToStopAsync(reader, token);
        Assert.Equal(5, Assert.Single(target.Events.OfType<DebuggerResumedEvent>()).RunToCursorLine);
        Assert.Equal(5, target.Stop.Line);
        Assert.True(target.Stop.WasRunToCursor);
        Assert.Equal(6, Assert.Single(target.Stop.Locals, variable => variable.Name == "value").RawValue);
        Assert.Empty(target.Stop.Breakpoints);
        Assert.Empty(session.GetBreakpointSnapshot());
        Assert.Equal(RunToCursorResult.StopChanged, await session.RunToCursorAsync(request, token));

        var refresh = await session.ExecuteDebuggerCommandAsync("$value", target.Stop.ActiveFrameIndex, token);
        Assert.True(refresh.DebugStopInfo?.WasRunToCursor);
        Assert.Empty(refresh.DebugStopInfo!.Breakpoints);
        await session.ResumeDebuggerAsync(DebugResumeActionKind.Continue, token);
        var rest = await FinishAsync(reader, token);
        Assert.Equal(10, Assert.Single(rest.OutputObjects));
        Assert.Empty(rest.Errors);
        await AssertNativeBreakpointCountAsync(session, 0, token);
    }

    [Fact]
    public async Task RunsToAnExecutableStatementInAVerifiedCallerFile()
    {
        const string caller = "& (Join-Path $PSScriptRoot 'leaf.ps1')\n$callerResult = 'assigned'\n'caller after'";
        const string leaf = "'leaf before'\n'leaf after'";
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(15));
        var token = deadline.Token;
        using var script = new Script(caller);
        var leafPath = Path.Combine(Path.GetDirectoryName(script.Path)!, "leaf.ps1");
        var unrelatedPath = Path.Combine(Path.GetDirectoryName(script.Path)!, "other.ps1");
        await File.WriteAllTextAsync(leafPath, leaf, token);
        await File.WriteAllTextAsync(unrelatedPath, caller, token);
        await using var session = new PowerShellSession("run-to-caller");
        var normal = await session.AddLineBreakpointAsync(leafPath, 2, token);
        var events = await session.ExecuteAsync(script.Request(source: caller) with { StepAtEntry = false }, token);
        var first = (await ReadToStopAsync(events, token)).Stop;
        Assert.Equal((leafPath, 2, 1), (first.ScriptPath, first.Line, first.Column));
        Assert.Contains(first.CallStack, frame => frame.ScriptPath == script.Path && frame.DataTips?.SourceText == caller);

        var request = new RunToCursorRequest(first.StopId, script.Path, caller, 2);
        Assert.Equal(RunToCursorResult.SourceChanged, await session.RunToCursorAsync(request with { SourcePath = unrelatedPath }, token));
        Assert.Equal(RunToCursorResult.SourceChanged, await session.RunToCursorAsync(request with { SourceText = "# changed\n" + caller }, token));
        await File.WriteAllTextAsync(script.Path, "throw 'do not read from disk again'", token);
        Assert.Equal(RunToCursorResult.Started, await session.RunToCursorAsync(request, token));

        var next = (await ReadToStopAsync(events, token)).Stop;
        Assert.Equal((script.Path, 2, 1), (next.ScriptPath, next.Line, next.Column));
        Assert.True(next.WasRunToCursor);
        Assert.NotEqual(first.StopId, next.StopId);
        Assert.DoesNotContain(next.Locals, local => local.Name == "callerResult" && local.DisplayValue == "assigned");
        Assert.Empty(next.Breakpoints);
        Assert.Equal(normal.Id, Assert.Single(session.GetBreakpointSnapshot()).Id);
        Assert.Equal(RunToCursorResult.StopChanged, await session.RunToCursorAsync(request, token));
        Assert.True(await session.TryResumeDebuggerAsync(DebugResumeActionKind.Continue, next.StopId, token));
        var summary = await FinishAsync(events, token);
        Assert.Empty(summary.Errors);
        Assert.Equal(new object[] { "leaf before", "leaf after", "caller after" }, summary.OutputObjects);
        await AssertNativeBreakpointCountAsync(session, 1, token);
    }

    [Fact]
    public async Task SelectsTheSecondStatementByColumnOnTheCurrentLine()
    {
        const string source = "$value = 1; $value += 2\n$value";
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(15));
        var token = deadline.Token;
        using var script = new Script(source);
        await using var session = new PowerShellSession("run-to-column");
        var reader = await session.ExecuteAsync(script.Request(source: source), token);
        var first = await ReadToStopAsync(reader, token);
        Assert.Equal((1, 1), (first.Stop.Line, first.Stop.Column));
        var secondColumn = source.IndexOf(';') + 3;
        Assert.Equal(RunToCursorResult.Started, await session.RunToCursorAsync(
            new(first.Stop.StopId, script.Path, source, 1, secondColumn + 2), token));
        var second = await ReadToStopAsync(reader, token);
        Assert.True(second.Stop.WasRunToCursor);
        Assert.Equal((1, secondColumn), (second.Stop.Line, second.Stop.Column));
        Assert.Equal(1, Assert.Single(second.Stop.Locals, local => local.Name == "value").RawValue);
        Assert.Empty(second.Stop.Breakpoints);
        await session.ResumeDebuggerAsync(DebugResumeActionKind.StepOver, token);
        var third = await ReadToStopAsync(reader, token);
        Assert.Equal(2, third.Stop.Line);
        Assert.False(third.Stop.WasRunToCursor);
        await session.ResumeDebuggerAsync(DebugResumeActionKind.Continue, token);
        Assert.Equal(3, Assert.Single((await FinishAsync(reader, token)).OutputObjects));
        await AssertNativeBreakpointCountAsync(session, 0, token);
    }

    [Theory]
    [InlineData(4, true)]
    [InlineData(3, false)]
    public async Task LaunchTargetsTheStatementOrDeclinesWithoutExecuting(int line, bool valid)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(15));
        var token = deadline.Token;
        using var script = new Script(Source);
        await using var session = new PowerShellSession("launch-to-cursor");
        var request = script.Request() with { StepAtEntry = false, CursorTarget = new(line, 1) };
        var events = await session.ExecuteAsync(request, token);
        if (valid)
        {
            var hit = await ReadToStopAsync(events, token);
            Assert.Equal(line, hit.Stop.Line);
            Assert.True(hit.Stop.WasRunToCursor);
            Assert.Empty(hit.Stop.Breakpoints);
            Assert.Equal(3, Assert.Single(hit.Stop.Locals, variable => variable.Name == "value").RawValue);
            await session.ResumeDebuggerAsync(DebugResumeActionKind.Continue, token);
            Assert.Equal(10, Assert.Single((await FinishAsync(events, token)).OutputObjects));
        }
        else
        {
            var summary = await FinishAsync(events, token);
            Assert.Empty(summary.OutputObjects);
            Assert.Contains("executable statement", summary.DebugSourceError, StringComparison.Ordinal);
        }
        await AssertNativeBreakpointCountAsync(session, 0, token);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RetiresThePrivateTargetAfterInterruptionOrUnreachedCompletion(bool interrupts)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(15));
        var token = deadline.Token;
        using var script = new Script(Source);
        await using var session = new PowerShellSession("run-to-cursor-cleanup");
        var normal = interrupts ? await session.AddLineBreakpointAsync(script.Path, 4, token) : null;
        var reader = await session.ExecuteAsync(script.Request(), token);
        var first = await ReadToStopAsync(reader, token);
        var target = interrupts ? 5 : 7;
        Assert.Equal(RunToCursorResult.Started, await session.RunToCursorAsync(new(first.Stop.StopId, script.Path, Source, target), token));
        if (normal is not null)
        {
            var interrupted = await ReadToStopAsync(reader, token);
            Assert.Equal(4, interrupted.Stop.Line);
            Assert.False(interrupted.Stop.WasRunToCursor);
            Assert.Equal(normal.Id, Assert.Single(interrupted.Stop.Breakpoints).Id);
            Assert.Equal(normal.Id, Assert.Single(session.GetBreakpointSnapshot()).Id);
            await session.ResumeDebuggerAsync(DebugResumeActionKind.Continue, token);
        }

        Assert.Equal(10, Assert.Single((await FinishAsync(reader, token)).OutputObjects));
        await AssertNativeBreakpointCountAsync(session, interrupts ? 1 : 0, token);
    }

    [Fact]
    public async Task RunningStopBeforeTheTargetClearsTheNativeBreakpoint()
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(15));
        var token = deadline.Token;
        using var gate = new DebuggerPauseTestGate();
        var source = $"$value = 1\n{gate.Call}\nStart-Sleep -Seconds 30\n$value";
        using var script = new Script(source);
        await using var session = new PowerShellSession("stop-running-to-cursor");
        var events = await session.ExecuteAsync(script.Request(source: source), token);
        var first = await ReadToStopAsync(events, token);
        Assert.Equal(RunToCursorResult.Started, await session.RunToCursorAsync(new(first.Stop.StopId, script.Path, source, 4), token));
        try
        {
            await gate.Entered.WaitAsync(token);
            Assert.Empty(session.GetBreakpointSnapshot());
            var stopping = session.StopAsync(token);
            gate.Release();
            await stopping.WaitAsync(token);
            Assert.True((await FinishAsync(events, token)).WasStopped);
        }
        finally
        {
            gate.Release();
        }
        await AssertNativeBreakpointCountAsync(session, 0, token);
    }

    private static async Task<(DebugStopInfo Stop, IReadOnlyList<SessionEvent> Events)> ReadToStopAsync(ChannelReader<SessionEvent> reader, CancellationToken token)
    {
        var previous = new List<SessionEvent>();
        await foreach (var item in reader.ReadAllAsync(token))
        {
            Assert.IsNotType<BreakpointChangedEvent>(item);
            if (item is DebuggerStoppedEvent stopped)
            {
                return (stopped.StopInfo, previous);
            }
            previous.Add(item);
        }
        throw new InvalidOperationException($"The pipeline completed without a stop: {string.Join("; ", previous.OfType<ErrorReceivedEvent>().Select(e => e.Text))}");
    }

    private static async Task<ExecutionSummary> FinishAsync(ChannelReader<SessionEvent> reader, CancellationToken token)
    {
        await foreach (var item in reader.ReadAllAsync(token))
        {
            Assert.IsNotType<DebuggerStoppedEvent>(item);
            Assert.IsNotType<BreakpointChangedEvent>(item);
            if (item is ExecutionCompletedEvent completed)
            {
                return completed.Summary;
            }
        }
        throw new InvalidOperationException("Expected an execution summary.");
    }

    private static async Task AssertNativeBreakpointCountAsync(PowerShellSession session, int count, CancellationToken token)
    {
        var reader = await session.ExecuteAsync(new ExecutionRequest("@(Get-PSBreakpoint).Count"), token);
        Assert.Equal(count, Assert.Single((await FinishAsync(reader, token)).OutputObjects));
        Assert.Equal(count, session.GetBreakpointSnapshot().Count);
    }

    private sealed class Script : IDisposable
    {
        private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("psa-cursor-");

        public Script(string text)
        {
            Path = System.IO.Path.Combine(_directory.FullName, "cursor.ps1");
            File.WriteAllText(Path, text);
        }

        public string Path { get; }

        public ExecutionRequest Request(bool inMemory = false, string source = Source) => new($"& '{Path}'", ExecutionKind.File, "Run to Cursor", Path,
            StartInDebugger: true, FileTextOverride: inMemory ? source : null, StepAtEntry: true,
            ExpectedSavedFileText: inMemory ? null : source);

        public void Dispose() => _directory.Delete(recursive: true);
    }
}
