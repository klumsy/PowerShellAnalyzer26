using System.Threading.Channels;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class DebuggerRestartAdmissionIntegrationTests
{
    [Fact]
    public async Task AFinishedLaunchCannotStopItsReplacementOrAnOrdinaryPipeline()
    {
        using var deadline = Deadline();
        var token = deadline.Token;
        using var fixture = new SavedLaunch();
        await using var session = new PowerShellSession("restart-launch-identity");
        var finished = await fixture.StartAsync(session, "'completed'", token);
        Assert.False((await ReadAsync<ExecutionCompletedEvent>(finished.Events, token)).Summary.WasStopped);
        Assert.False(await session.TryStopDebugLaunchAsync(finished.Id, token));

        var current = await fixture.StartAsync(session, "'started'\nStart-Sleep -Seconds 60\n'unreachable'", token);
        await ReadAsync<OutputReceivedEvent>(current.Events, token);
        Assert.False(await session.TryStopDebugLaunchAsync(finished.Id, token));
        Assert.False(await session.TryStopDebugLaunchAsync(Guid.Empty, token));
        Assert.True(await session.TryStopDebugLaunchAsync(current.Id, token));
        Assert.False(await session.TryStopDebugLaunchAsync(current.Id, token));
        var completion = (await ReadAsync<ExecutionCompletedEvent>(current.Events, token)).Summary;
        Assert.True(completion.WasStopped);
        Assert.Single(completion.OutputObjects);
        Assert.Empty(completion.Errors);

        var command = await session.ExecuteAsync(new ExecutionRequest("$Host.UI.ReadLine()")
            { AllowHostInteraction = true }, token);
        var prompt = await ReadAsync<HostPromptRequestedEvent>(command, token);
        Assert.False(await session.TryStopDebugLaunchAsync(current.Id, token));
        Assert.True(session.TryReplyToHostPrompt(prompt.Request.Id, new HostPromptResponse.Line("ordinary pipeline finished")));
        var ordinary = (await ReadAsync<ExecutionCompletedEvent>(command, token)).Summary;
        Assert.False(ordinary.WasStopped);
        Assert.Empty(ordinary.Errors);
        Assert.Equal("ordinary pipeline finished", Assert.Single(ordinary.OutputObjects));
    }

    [Fact]
    public async Task LaunchAdmissionCanStopItsOwnLateLocalBreakpoint()
    {
        using var deadline = Deadline();
        var token = deadline.Token;
        using var fixture = new SavedLaunch();
        await using var session = new PowerShellSession("restart-launch-late-breakpoint");
        var script = "'entry'\n'unreachable'";
        var running = await fixture.StartAsync(session, script, token, stepAtEntry: true);
        var stop = (await ReadAsync<DebuggerStoppedEvent>(running.Events, token)).StopInfo;
        Assert.Equal(fixture.Path, stop.ScriptPath);
        Assert.False(stop.IsAttachedRunspace);
        Assert.False(await session.TryStopDebugLaunchAsync(Guid.NewGuid(), token));
        Assert.True(await session.TryStopDebugLaunchAsync(running.Id, token));
        Assert.Equal(DebugResumeActionKind.Stop, (await ReadAsync<DebuggerResumedEvent>(running.Events, token)).Action);
        var completion = (await ReadAsync<ExecutionCompletedEvent>(running.Events, token)).Summary;
        Assert.True(completion.WasStopped);
        Assert.Empty(completion.OutputObjects);
        Assert.Empty(completion.Errors);
    }

    [Fact]
    public async Task OnlyTheAdmittedLaunchCanRetireItsPendingPrompt()
    {
        using var deadline = Deadline();
        var token = deadline.Token;
        using var fixture = new SavedLaunch();
        await using var session = new PowerShellSession("restart-launch-host-input");
        var running = await fixture.StartAsync(session, "$null = Read-Host -Prompt 'restart gate'\n'unreachable'", token);
        var prompt = await ReadAsync<HostPromptRequestedEvent>(running.Events, token);
        Assert.False(await session.TryStopDebugLaunchAsync(Guid.NewGuid(), token));
        Assert.True(await session.TryStopDebugLaunchAsync(running.Id, token));
        Assert.Equal(prompt.Request.Id, (await ReadAsync<HostPromptClosedEvent>(running.Events, token)).RequestId);
        var completion = (await ReadAsync<ExecutionCompletedEvent>(running.Events, token)).Summary;
        Assert.True(completion.WasStopped);
        Assert.Empty(completion.OutputObjects);
    }

    private static CancellationTokenSource Deadline()
    {
        var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(20));
        return deadline;
    }

    private static async Task<T> ReadAsync<T>(ChannelReader<SessionEvent> events, CancellationToken token) where T : SessionEvent
    {
        await foreach (var item in events.ReadAllAsync(token))
        {
            if (item is T expected)
            {
                return expected;
            }
            Assert.IsNotType<ExecutionCompletedEvent>(item);
        }
        throw new InvalidOperationException($"Missing event {typeof(T).Name}.");
    }

    private sealed class SavedLaunch : IDisposable
    {
        private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("psa-restart-admission-");
        internal string Path => System.IO.Path.Combine(_directory.FullName, "entry.ps1");

        internal async Task<(Guid Id, ChannelReader<SessionEvent> Events)> StartAsync(PowerShellSession session,
            string source, CancellationToken token, bool stepAtEntry = false)
        {
            await File.WriteAllTextAsync(Path, source, token);
            var id = Guid.NewGuid();
            var command = $"& '{Path.Replace("'", "''", StringComparison.Ordinal)}'";
            return (id, await session.ExecuteAsync(new ExecutionRequest(command, ExecutionKind.File,
                SourcePath: Path, StartInDebugger: true, StepAtEntry: stepAtEntry, ExpectedSavedFileText: source)
                { DebugLaunchId = id, AllowHostInteraction = true }, token));
        }

        public void Dispose() => _directory.Delete(recursive: true);
    }
}
