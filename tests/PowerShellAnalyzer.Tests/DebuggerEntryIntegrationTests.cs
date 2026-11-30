using System.Threading.Channels;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class DebuggerEntryIntegrationTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StepsBeforeFirstStatementWithFileIdentityAndNoBreakpoints(bool dirty)
    {
        const string source = "# leading comment\n\n$first = 'in-memory-or-saved'\n$first\n$PSCommandPath\n$PSScriptRoot";
        using var script = new EntryScript(dirty ? "'stale disk contents'" : source);
        await using var session = new PowerShellSession("step-at-entry");
        var token = TestContext.Current.CancellationToken;
        var reader = await session.ExecuteAsync(script.Request(dirty ? source : null), token);

        var stop = await ReadFirstStopAsync(reader);
        Assert.Equal(script.Path, stop.ScriptPath);
        Assert.Equal(3, stop.Line);
        Assert.Empty(stop.Breakpoints);
        Assert.DoesNotContain(stop.Locals, local => local.Name == "first" && local.DisplayValue == "in-memory-or-saved");
        Assert.Empty(session.GetBreakpointSnapshot());

        await session.ResumeDebuggerAsync(DebugResumeActionKind.StepInto, token);
        Assert.Equal(4, (await ReadFirstStopAsync(reader, afterResume: true)).Line);
        await session.ResumeDebuggerAsync(DebugResumeActionKind.Continue, token);
        var remaining = await ReadToEndAsync(reader);
        var summary = Assert.Single(remaining.OfType<ExecutionCompletedEvent>()).Summary;
        Assert.Empty(summary.Errors);
        Assert.Equal(new object[] { "in-memory-or-saved", script.Path, System.IO.Path.GetDirectoryName(script.Path)! }, summary.OutputObjects);
        Assert.DoesNotContain(remaining, item => item is DebuggerStoppedEvent or BreakpointChangedEvent);
        Assert.Empty(session.GetBreakpointSnapshot());
        if (dirty)
        {
            Assert.Equal("'stale disk contents'", File.ReadAllText(script.Path));
        }

        await AssertNormalRunAsync(session);
    }

    [Fact]
    public async Task DoesNotHideARealBreakpointInTheWrapper()
    {
        using var script = new EntryScript("'user source'");
        await using var session = new PowerShellSession("step-at-entry-real-breakpoint");
        var token = TestContext.Current.CancellationToken;
        var setup = await session.ExecuteAsync(new ExecutionRequest("Set-PSBreakpoint -Variable PSStyle -Mode Read | Out-Null"), token);
        var setupEvents = await ReadToEndAsync(setup);
        var breakpoint = Assert.Single(setupEvents.OfType<BreakpointChangedEvent>()).Breakpoint;
        Assert.NotNull(breakpoint);

        var reader = await session.ExecuteAsync(script.Request(), token);
        var stop = await ReadFirstStopAsync(reader);
        Assert.Empty(stop.ScriptPath);
        Assert.True(stop.CallStack[stop.ActiveFrameIndex].IsHostInfrastructure);
        Assert.Equal(breakpoint.Id, Assert.Single(stop.Breakpoints).Id);
        Assert.True(await session.RemoveBreakpointAsync(breakpoint.Id, token));
        await session.ResumeDebuggerAsync(DebugResumeActionKind.Continue, token);
        var remaining = await ReadToEndAsync(reader);
        Assert.Contains("user source", Assert.Single(remaining.OfType<ExecutionCompletedEvent>()).Summary.OutputObjects);
        Assert.DoesNotContain(remaining, item => item is DebuggerStoppedEvent);
    }

    [Theory]
    [InlineData("# no executable statement", false, false)]
    [InlineData("# no executable statement", true, false)]
    [InlineData("if (", false, true)]
    [InlineData("if (", true, true)]
    public async Task LaunchWithoutAnEntryCompletesAndClearsStepping(string source, bool dirty, bool hasErrors)
    {
        using var script = new EntryScript(dirty ? "'stale disk contents'" : source);
        await using var session = new PowerShellSession("step-at-entry-no-entry");
        var reader = await session.ExecuteAsync(script.Request(dirty ? source : null), TestContext.Current.CancellationToken);
        var events = await ReadToEndAsync(reader);
        Assert.DoesNotContain(events, item => item is DebuggerStoppedEvent or DebuggerResumedEvent or BreakpointChangedEvent);
        var summary = Assert.Single(events.OfType<ExecutionCompletedEvent>()).Summary;
        Assert.Equal(hasErrors, summary.Errors.Count > 0);
        Assert.Empty(summary.OutputObjects);
        await AssertNormalRunAsync(session);
    }

    [Fact]
    public async Task WrapperOnlyStopsDoNotCollectLocals()
    {
        using var script = new EntryScript("# no user stop");
        await using var session = new PowerShellSession("step-at-entry-no-wrapper-locals");
        var token = TestContext.Current.CancellationToken;
        var setup = await session.ExecuteAsync(new ExecutionRequest("""
            function global:Get-Variable {
                param([int]$Scope)
                $global:psaEntryRan = $true
                Microsoft.PowerShell.Utility\Get-Variable -Scope $Scope
            }
            """), token);
        Assert.Empty(Assert.Single((await ReadToEndAsync(setup)).OfType<ExecutionCompletedEvent>()).Summary.Errors);

        var reader = await session.ExecuteAsync(script.Request(), token);
        var events = await ReadToEndAsync(reader);
        Assert.DoesNotContain(events, item => item is DebuggerStoppedEvent or DebuggerResumedEvent);
        Assert.Empty(Assert.Single(events.OfType<ExecutionCompletedEvent>()).Summary.Errors);
        await AssertNormalRunAsync(session);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StoppingAtEntryPreventsTheFirstStatementAndReleasesTheRunspace(bool cancelRequest)
    {
        using var script = new EntryScript("$global:psaEntryRan = $true");
        await using var session = new PowerShellSession("step-at-entry-stop");
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var reader = await session.ExecuteAsync(script.Request(), cancellation.Token);
        Assert.Equal(script.Path, (await ReadFirstStopAsync(reader)).ScriptPath);

        if (cancelRequest)
        {
            cancellation.Cancel();
        }
        else
        {
            await session.StopAsync(TestContext.Current.CancellationToken);
        }

        var events = await ReadToEndAsync(reader);
        Assert.Equal(DebugResumeActionKind.Stop, Assert.Single(events.OfType<DebuggerResumedEvent>()).Action);
        var summary = Assert.Single(events.OfType<ExecutionCompletedEvent>()).Summary;
        Assert.True(summary.WasStopped);
        Assert.Empty(summary.Errors);
        Assert.Empty(session.GetBreakpointSnapshot());
        await AssertNormalRunAsync(session);
    }

    [Fact]
    public async Task EntryRequestCanBeCancelledAfterContinuing()
    {
        using var script = new EntryScript("$Host.UI.WriteLine('running'); Start-Sleep -Seconds 30; $global:psaEntryRan = $true");
        await using var session = new PowerShellSession("step-at-entry-cancel-running");
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        using var timeout = TestTimeout();
        var reader = await session.ExecuteAsync(script.Request(), cancellation.Token);
        await ReadFirstStopAsync(reader);
        await session.ResumeDebuggerAsync(DebugResumeActionKind.Continue, timeout.Token);
        Assert.IsType<DebuggerResumedEvent>(await reader.ReadAsync(timeout.Token));
        Assert.Equal("running", Assert.IsType<ConsoleTextReceivedEvent>(await reader.ReadAsync(timeout.Token)).Text);

        cancellation.Cancel();

        var events = await ReadToEndAsync(reader);
        Assert.True(Assert.Single(events.OfType<ExecutionCompletedEvent>()).Summary.WasStopped);
        await AssertNormalRunAsync(session);
    }

    private static async Task AssertNormalRunAsync(PowerShellSession session)
    {
        var reader = await session.ExecuteAsync(new ExecutionRequest("[bool]$global:psaEntryRan; 'next run'"),
            TestContext.Current.CancellationToken);
        var events = await ReadToEndAsync(reader);
        Assert.DoesNotContain(events, item => item is DebuggerStoppedEvent or DebuggerResumedEvent or BreakpointChangedEvent);
        var summary = Assert.Single(events.OfType<ExecutionCompletedEvent>()).Summary;
        Assert.Equal(new object[] { false, "next run" }, summary.OutputObjects);
        Assert.Empty(summary.Errors);
    }

    private static async Task<DebugStopInfo> ReadFirstStopAsync(ChannelReader<SessionEvent> reader, bool afterResume = false)
    {
        using var timeout = TestTimeout();
        var expectedPrelude = afterResume ? typeof(DebuggerResumedEvent) : typeof(ExecutionStartedEvent);
        Assert.Equal(expectedPrelude, (await reader.ReadAsync(timeout.Token)).GetType());
        return Assert.IsType<DebuggerStoppedEvent>(await reader.ReadAsync(timeout.Token)).StopInfo;
    }

    private static async Task<IReadOnlyList<SessionEvent>> ReadToEndAsync(ChannelReader<SessionEvent> reader)
    {
        using var timeout = TestTimeout();
        var events = new List<SessionEvent>();
        await foreach (var item in reader.ReadAllAsync(timeout.Token))
        {
            events.Add(item);
        }

        return events;
    }

    private static CancellationTokenSource TestTimeout()
    {
        var source = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        source.CancelAfter(TimeSpan.FromSeconds(10));
        return source;
    }

    private sealed class EntryScript : IDisposable
    {
        private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("psa-step-entry-");

        public EntryScript(string source)
        {
            Path = System.IO.Path.Combine(_directory.FullName, "script's source.ps1");
            File.WriteAllText(Path, source);
        }

        public string Path { get; }

        public ExecutionRequest Request(string? fileTextOverride = null) => new(
            $"& '{Path.Replace("'", "''", StringComparison.Ordinal)}'", ExecutionKind.File, SourcePath: Path,
            StartInDebugger: true, FileTextOverride: fileTextOverride, StepAtEntry: true);

        public void Dispose() => _directory.Delete(recursive: true);
    }
}
