using System.Management.Automation;
using System.Threading.Channels;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Application.Services;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class DebugErrorPolicyTests
{
    [Theory]
    [InlineData(false, "Write-Error 'relay failed'", true)]
    [InlineData(true, "Write-Error 'relay failed'", true)]
    [InlineData(true, "throw 'relay failed'", false)]
    public async Task PrivateLaunchesUseTheirConfiguredErrorPolicy(bool breakOnErrors, string errorLine, bool runsTail)
    {
        using var deadline = Deadline();
        var token = deadline.Token;
        using var files = new ScriptFile();
        var script = $"param([int]$Reading)\nWrite-Error 'keep going' -ErrorAction Continue\n{errorLine}\n'resumed tail'\n";
        await File.WriteAllTextAsync(files.Path, script, token);
        Assert.True(ScriptLaunchOptions.TryParse(null, """{"Reading":41}""", "[]", out var options, out var error), error);
        await using var invocation = await new OwnedScriptDebugLauncher(new ObjectInspectionService())
            .LaunchAsync(files.Path, script, [], options, token, breakOnErrors);

        var first = Assert.IsType<DebuggerStoppedEvent>(await ReadNextStopOrCompletionAsync(invocation.Events, token)).StopInfo;
        Assert.Equal((files.Path, 2), (first.ScriptPath, first.Line));
        Assert.True(await invocation.TryResumeAsync(first.StopId, DebugResumeActionKind.Continue).WaitAsync(token));
        var next = await ReadNextStopOrCompletionAsync(invocation.Events, token);
        if (breakOnErrors)
        {
            var fault = Assert.IsType<DebuggerStoppedEvent>(next).StopInfo;
            Assert.Equal((files.Path, 3), (fault.ScriptPath, fault.Line));
            Assert.Empty(fault.Breakpoints);
            Assert.Contains(fault.Locals, variable => variable.Name.Equals("Reading", StringComparison.OrdinalIgnoreCase)
                && Equals(variable.RawValue, 41));
            Assert.Equal(script, Assert.Single(fault.CallStack, frame => frame.Index == fault.ActiveFrameIndex).DataTips?.SourceText);
            Assert.True(await invocation.TryResumeAsync(fault.StopId, DebugResumeActionKind.Continue).WaitAsync(token));
            next = await ReadNextStopOrCompletionAsync(invocation.Events, token);
        }
        var summary = Assert.IsType<ExecutionCompletedEvent>(next).Summary;
        Assert.False(summary.WasStopped);
        Assert.Contains(summary.Errors, message => message.Contains("relay failed", StringComparison.Ordinal));
        Assert.Equal(runsTail, summary.OutputObjects.Contains("resumed tail"));
    }

    [Theory]
    [InlineData(false, "Write-Error 'relay failed'", true)]
    [InlineData(true, "Write-Error 'relay failed'", true)]
    [InlineData(false, "Get-Item -LiteralPath \"$PSScriptRoot/relay failed\"", true)]
    [InlineData(false, "throw 'relay failed'", false)]
    public async Task NativeErrorsStopAtTheOriginalScriptBeforeTheOutcome(bool draft, string errorLine, bool runsTail)
    {
        using var deadline = Deadline();
        var token = deadline.Token;
        using var files = new ScriptFile();
        var script = $"$reading = 41\n{errorLine}\n'resumed tail'\n";
        await File.WriteAllTextAsync(files.Path, draft ? "throw 'disk script must not run'" : script, token);
        await using var session = new PowerShellSession("break-on-error");
        var events = await RunAsync(session, new("Debug relay", ExecutionKind.File, SourcePath: files.Path, StartInDebugger: true,
            ExpectedSavedFileText: draft ? null : script, FileTextOverride: draft ? script : null)
        {
            BreakOnErrors = true
        }, token);
        var stop = Assert.Single(events.OfType<DebuggerStoppedEvent>()).StopInfo;
        Assert.Equal((files.Path, 2), (stop.ScriptPath, stop.Line));
        Assert.Empty(stop.Breakpoints);
        Assert.Contains(stop.Locals, variable => variable.Name == "reading");
        var summary = Assert.Single(events.OfType<ExecutionCompletedEvent>()).Summary;
        if (!summary.Errors.Any(error => error.Contains("relay failed", StringComparison.Ordinal)))
            Assert.Fail(string.Join(Environment.NewLine, summary.Errors));
        Assert.Equal(runsTail, summary.OutputObjects.Contains("resumed tail"));
        var preferences = await RunAsync(session, new("$ErrorActionPreference.ToString(); Write-Error 'normal REPL error'"), token);
        Assert.DoesNotContain(preferences, item => item is DebuggerStoppedEvent);
        Assert.Equal("Continue", Assert.Single(Assert.Single(preferences.OfType<ExecutionCompletedEvent>()).Summary.OutputObjects));
    }

    [Fact]
    public async Task AnErrorInDebugConsoleDoesNotReplaceTheOriginalErrorStop()
    {
        using var deadline = Deadline();
        var token = deadline.Token;
        using var files = new ScriptFile();
        const string script = "Write-Error 'source error'\nWrite-Error 'next source error'\n'must not execute after Stop'\n";
        await File.WriteAllTextAsync(files.Path, script, token);
        await using var session = new PowerShellSession("break-on-error-console");
        var reader = await session.ExecuteAsync(new("Debug relay", ExecutionKind.File, SourcePath: files.Path,
            StartInDebugger: true, ExpectedSavedFileText: script) { BreakOnErrors = true }, token);
        var first = Assert.IsType<DebuggerStoppedEvent>(await ReadNextStopOrCompletionAsync(reader, token)).StopInfo;
        var input = new DebuggerConsoleRequest(Guid.NewGuid(), first.StopId, first.ActiveFrameIndex, "Write-Error 'console error'");
        Assert.True(await session.TryExecuteDebuggerCommandAsync(input, token));
        DebuggerCommandCompletedEvent? evaluation = null;
        while (evaluation is null)
        {
            var next = await reader.ReadAsync(token);
            Assert.False(next is DebuggerStoppedEvent or ExecutionCompletedEvent);
            evaluation = next as DebuggerCommandCompletedEvent;
        }
        var summary = Assert.IsType<ExecutionSummary>(evaluation.Summary);
        Assert.Contains(summary.OutputObjects, value =>
            (value is PSObject wrapped ? wrapped.BaseObject : value) is ErrorRecord error &&
            error.ToString().Contains("console error", StringComparison.Ordinal));
        Assert.Equal(first.StopId, summary.DebugStopInfo?.StopId);
        Assert.Equal(first.Line, summary.DebugStopInfo?.Line);
        Assert.True(await session.TryResumeDebuggerAsync(DebugResumeActionKind.Continue, first.StopId, token));
        var second = Assert.IsType<DebuggerStoppedEvent>(await ReadNextStopOrCompletionAsync(reader, token)).StopInfo;
        Assert.Equal(2, second.Line);
        Assert.True(await session.TryResumeDebuggerAsync(DebugResumeActionKind.Stop, second.StopId, token));
        var finished = Assert.IsType<ExecutionCompletedEvent>(await ReadNextStopOrCompletionAsync(reader, token));
        Assert.True(finished.Summary.WasStopped);
        Assert.Empty(finished.Summary.OutputObjects);
    }

    [Fact]
    public async Task ExplicitOverridesAndScriptsWithoutTheOptionKeepNativeErrorHandling()
    {
        using var deadline = Deadline();
        var token = deadline.Token;
        using var files = new ScriptFile();
        const string script = "Write-Error 'overridden' -ErrorAction Continue\n'after'\n";
        await File.WriteAllTextAsync(files.Path, script, token);
        await using var session = new PowerShellSession("break-on-error-override");
        var request = new ExecutionRequest("Debug relay", ExecutionKind.File, SourcePath: files.Path,
            StartInDebugger: true, ExpectedSavedFileText: script) { BreakOnErrors = true };
        var events = await RunAsync(session, request, token);
        Assert.DoesNotContain(events, item => item is DebuggerStoppedEvent);
        Assert.Contains("overridden", Assert.Single(Assert.Single(events.OfType<ExecutionCompletedEvent>()).Summary.Errors),
            StringComparison.Ordinal);

        const string ordinary = "Write-Error 'ordinary'\n'after'\n";
        await File.WriteAllTextAsync(files.Path, ordinary, token);
        events = await RunAsync(session, request with { BreakOnErrors = false, ExpectedSavedFileText = ordinary }, token);
        Assert.DoesNotContain(events, item => item is DebuggerStoppedEvent);
        Assert.Equal("after", Assert.Single(Assert.Single(events.OfType<ExecutionCompletedEvent>()).Summary.OutputObjects));
    }

    private static async Task<List<SessionEvent>> RunAsync(PowerShellSession session, ExecutionRequest request, CancellationToken token)
    {
        var reader = await session.ExecuteAsync(request, token);
        var events = new List<SessionEvent>();
        await foreach (var entry in reader.ReadAllAsync(token))
        {
            events.Add(entry);
            if (entry is DebuggerStoppedEvent stopped)
                Assert.True(await session.TryResumeDebuggerAsync(DebugResumeActionKind.Continue, stopped.StopInfo.StopId, token));
        }
        return events;
    }

    private static async Task<SessionEvent> ReadNextStopOrCompletionAsync(ChannelReader<SessionEvent> reader, CancellationToken token)
    {
        await foreach (var entry in reader.ReadAllAsync(token))
            if (entry is DebuggerStoppedEvent or ExecutionCompletedEvent)
                return entry;
        throw new InvalidOperationException("The pipeline closed without a stop or summary.");
    }

    private static CancellationTokenSource Deadline()
    {
        var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(15));
        return deadline;
    }

    private sealed class ScriptFile : IDisposable
    {
        private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("psa-debug-error-");
        internal string Path => System.IO.Path.Combine(_directory.FullName, "Relay.ps1");
        public void Dispose() => _directory.Delete(recursive: true);
    }
}
