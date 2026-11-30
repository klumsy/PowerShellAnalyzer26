using System.Text;
using System.Threading.Channels;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class VerifiedDebugSourceIntegrationTests
{
    [Fact]
    public async Task RefusesDifferentDiskTextBeforeBindingOrExecutingTheScript()
    {
        using var deadline = Deadline();
        var token = deadline.Token;
        using var fixture = new DebugScript();
        await using var session = new PowerShellSession("verified-debug-mismatch");
        const string openText = "'open draft'\n'next statement'\n";
        await File.WriteAllTextAsync(fixture.Path, openText, token);
        var bp = await session.AddLineBreakpointAsync(fixture.Path, 2, cancellationToken: token);
        await File.WriteAllTextAsync(fixture.Path, "$global:psaUnexpected = 'replacement ran'\n'new disk text'\n", token);

        var request = Request(fixture.Path, openText, stepAtEntry: true) with { LineBreakpointTargets = [new(bp.Id, 1)] };
        var events = await DrainAsync(await session.ExecuteAsync(request, token), token);
        var summary = Assert.Single(events.OfType<ExecutionCompletedEvent>()).Summary;
        Assert.Contains("changed on disk", summary.DebugSourceError);
        Assert.Contains("Revert to Saved", Assert.Single(summary.Errors), StringComparison.Ordinal);
        Assert.Empty(summary.OutputObjects);
        Assert.DoesNotContain(events, item => item is DebuggerStoppedEvent or BreakpointChangedEvent);
        Assert.Equal(2, Assert.Single(session.GetBreakpointSnapshot(), point => point.Id == bp.Id).Line);

        var control = await DrainAsync(await session.ExecuteAsync(new("$null -eq $global:psaUnexpected"), token), token);
        Assert.Equal(true, Assert.Single(Assert.Single(control.OfType<ExecutionCompletedEvent>()).Summary.OutputObjects));
    }

    [Fact]
    public async Task ContinuesTheVerifiedNativeFileAfterTheDiskChangesDuringTheStop()
    {
        using var deadline = Deadline();
        var token = deadline.Token;
        using var fixture = new DebugScript("run[1].ps1");
        const string source = "'verified body'\r\n$PSCommandPath\r\n$PSScriptRoot\r\n$MyInvocation.MyCommand.CommandType.ToString()\r\n";
        await File.WriteAllTextAsync(fixture.Path, source, new UnicodeEncoding(), token);
        await File.WriteAllTextAsync(System.IO.Path.Combine(fixture.Directory, "run1.ps1"), "'wrong wildcard sibling'", token);
        await using var session = new PowerShellSession("verified-native-file");
        var reader = await session.ExecuteAsync(Request(fixture.Path, source, stepAtEntry: true), token);
        var firstStop = await ReadStopAsync(reader, token);
        Assert.Equal((fixture.Path, 1), (firstStop.ScriptPath, firstStop.Line));

        await File.WriteAllTextAsync(fixture.Path, "'later disk text'", token);
        await session.ResumeDebuggerAsync(DebugResumeActionKind.Continue, token);
        var remaining = await DrainAsync(reader, token);
        var summary = Assert.Single(remaining.OfType<ExecutionCompletedEvent>()).Summary;
        Assert.Null(summary.DebugSourceError);
        Assert.Empty(summary.Errors);
        Assert.Equal(new object?[] { "verified body", fixture.Path, fixture.Directory, "ExternalScript" }, summary.OutputObjects);
    }

    [Fact]
    public async Task NativeRequiresStillPreventsTheVerifiedBodyFromRunning()
    {
        using var deadline = Deadline();
        var token = deadline.Token;
        using var fixture = new DebugScript();
        const string source = "#requires -Version 99.0\n'do not run'\n";
        await File.WriteAllTextAsync(fixture.Path, source, token);
        await using var session = new PowerShellSession("verified-native-requires");
        var events = await DrainAsync(await session.ExecuteAsync(Request(fixture.Path, source), token), token);
        var summary = Assert.Single(events.OfType<ExecutionCompletedEvent>()).Summary;
        Assert.Null(summary.DebugSourceError);
        Assert.Contains(summary.Errors, error => error.Contains("99.0", StringComparison.Ordinal));
        Assert.Empty(summary.OutputObjects);
        Assert.DoesNotContain(events, item => item is DebuggerStoppedEvent);
    }

    private static ExecutionRequest Request(string path, string source, bool stepAtEntry = false) => new(
        $"& '{path.Replace("'", "''", StringComparison.Ordinal)}'", ExecutionKind.File, SourcePath: path,
        StartInDebugger: true, StepAtEntry: stepAtEntry, ExpectedSavedFileText: source);

    private static async Task<DebugStopInfo> ReadStopAsync(ChannelReader<SessionEvent> reader, CancellationToken token)
    {
        await foreach (var item in reader.ReadAllAsync(token))
        {
            Assert.False(item is ErrorReceivedEvent, $"Unexpected error: {item}");
            if (item is DebuggerStoppedEvent breakpoint)
            {
                return breakpoint.StopInfo;
            }
        }
        throw new InvalidOperationException("Expected an entry stop.");
    }

    private static async Task<List<SessionEvent>> DrainAsync(ChannelReader<SessionEvent> reader, CancellationToken token)
    {
        var events = new List<SessionEvent>();
        await foreach (var item in reader.ReadAllAsync(token))
        {
            events.Add(item);
        }
        return events;
    }

    private static CancellationTokenSource Deadline()
    {
        var source = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        source.CancelAfter(TimeSpan.FromSeconds(15));
        return source;
    }

    private sealed class DebugScript(string fileName = "verified.ps1") : IDisposable
    {
        private readonly DirectoryInfo _directory = System.IO.Directory.CreateTempSubdirectory("psa-verified-debug-");
        public string Directory => _directory.FullName;
        public string Path => System.IO.Path.Combine(Directory, fileName);
        public void Dispose() => _directory.Delete(recursive: true);
    }
}
