using System.Threading.Channels;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class NamedBreakpointIntegrationTests
{
    [Fact]
    public async Task ScopedCommandBreakpointCanBeManagedWhilePausedAndStaysInItsRunspace()
    {
        using var timeout = CreateTimeout();
        var ct = timeout.Token;
        using var scripts = new ScriptDirectory();
        const string body = "Write-Output 'first'\nWrite-Output 'second'";
        var script = scripts.Write("target.ps1", body);
        var otherScript = scripts.Write("other.ps1", body);
        await using IPowerShellSession session = new PowerShellSession("named-breakpoints");
        await using IPowerShellSession otherSession = new PowerShellSession("other-runspace");

        var command = await session.AddNamedBreakpointAsync(BreakpointKind.Command, " Write-Outpu? ",
            sourcePath: script, cancellationToken: ct);
        Assert.Equal(new BreakpointInfo(command.Id, script, 0, 0, true)
            { Kind = BreakpointKind.Command, Target = "Write-Outpu?", IsWorkspaceOwned = true }, command);
        Assert.Equal(command, Assert.Single(session.GetBreakpointSnapshot()));
        await AssertCompletedAsync(await ExecuteFileAsync(session, otherScript, ct), ct);
        await AssertCompletedAsync(await ExecuteFileAsync(otherSession, script, ct), ct);
        Assert.Empty(otherSession.GetBreakpointSnapshot());
        Assert.False(await otherSession.RemoveBreakpointAsync(command.Id, ct));
        Assert.Equal(command, Assert.Single(session.GetBreakpointSnapshot()));

        var events = await ExecuteFileAsync(session, script, ct);
        var stop = await ReadStopAsync(events, ct);
        Assert.Equal((script, 1), (stop.ScriptPath, stop.Line));
        Assert.Equal(command with { HitCount = 1 }, Assert.Single(stop.Breakpoints));
        Assert.Equal(command with { HitCount = 1 }, Assert.Single(session.GetBreakpointSnapshot()));

        var variable = await session.AddNamedBreakpointAsync(BreakpointKind.Variable, "$psaNamedUnused", cancellationToken: ct);
        Assert.Equal(new BreakpointInfo(variable.Id, string.Empty, 0, 0, true)
            { Kind = BreakpointKind.Variable, Target = "psaNamedUnused", Access = VariableBreakpointAccess.Write, IsWorkspaceOwned = true }, variable);
        Assert.True(await session.RemoveBreakpointAsync(variable.Id, ct));
        Assert.True(await session.SetBreakpointEnabledAsync(command.Id, false, ct));
        Assert.Equal(command with { Enabled = false, HitCount = 1 }, Assert.Single(session.GetBreakpointSnapshot()));
        await session.ResumeDebuggerAsync(DebugResumeActionKind.Continue, ct);
        await AssertCompletedAsync(events, ct);
        Assert.Equal(1, Assert.Single(session.GetBreakpointSnapshot()).HitCount);

        Assert.True(await session.SetBreakpointEnabledAsync(command.Id, true, ct));
        events = await ExecuteFileAsync(session, script, ct);
        Assert.Equal(command with { HitCount = 2 }, Assert.Single((await ReadStopAsync(events, ct)).Breakpoints));
        Assert.True(await session.RemoveBreakpointAsync(command.Id, ct));
        await session.ResumeDebuggerAsync(DebugResumeActionKind.Continue, ct);
        await AssertCompletedAsync(events, ct);
        Assert.Empty(session.GetBreakpointSnapshot());
    }

    [Theory]
    [InlineData(VariableBreakpointAccess.Write, new[] { 1 })]
    [InlineData(VariableBreakpointAccess.Read, new[] { 2 })]
    [InlineData(VariableBreakpointAccess.ReadWrite, new[] { 1, 2 })]
    public async Task VariableBreakpointStopsAtTheRequestedAccesses(VariableBreakpointAccess access, int[] lines)
    {
        using var timeout = CreateTimeout();
        var ct = timeout.Token;
        using var scripts = new ScriptDirectory();
        const string body = "${psa named value} = 7\nWrite-Output ${psa named value}";
        var script = scripts.Write("variable.ps1", body);
        var otherScript = scripts.Write("other.ps1", body);
        await using var session = new PowerShellSession("variable-access");
        var variable = await session.AddNamedBreakpointAsync(BreakpointKind.Variable, "${psa named value}", access, script, ct);
        Assert.Equal(new BreakpointInfo(variable.Id, script, 0, 0, true)
            { Kind = BreakpointKind.Variable, Target = "psa named value", Access = access, IsWorkspaceOwned = true }, variable);

        await AssertCompletedAsync(await ExecuteFileAsync(session, otherScript, ct), ct);
        var events = await ExecuteFileAsync(session, script, ct);
        for (var index = 0; index < lines.Length; index++)
        {
            var stop = await ReadStopAsync(events, ct);
            Assert.Equal((script, lines[index]), (stop.ScriptPath, stop.Line));
            Assert.Equal(variable with { HitCount = index + 1 }, Assert.Single(stop.Breakpoints));
            Assert.Equal(variable with { HitCount = index + 1 }, Assert.Single(session.GetBreakpointSnapshot()));
            await session.ResumeDebuggerAsync(DebugResumeActionKind.Continue, ct);
        }

        Assert.Equal(7, Assert.Single((await AssertCompletedAsync(events, ct)).OutputObjects));
        Assert.Equal(lines.Length, Assert.Single(session.GetBreakpointSnapshot()).HitCount);
    }

    [Fact]
    public async Task ConsoleActionsAndHitsThatDoNotStopArePreserved()
    {
        using var timeout = CreateTimeout();
        var ct = timeout.Token;
        using var scripts = new ScriptDirectory();
        var script = scripts.Write("console.ps1", """
            $psaShouldBreak = $false
            $psaNamedValue = 9
            Write-Output $psaNamedValue
            $psaShouldBreak = $true
            Write-Output 'stop'
            """);
        await using var session = new PowerShellSession("console-breakpoints");
        var quoted = Quote(script);
        var setup = await session.ExecuteAsync(new ExecutionRequest($$"""
            $null = Set-PSBreakpoint -Script {{quoted}} -Command Write-Output -Action { if ($psaShouldBreak) { break } }
            $null = Set-PSBreakpoint -Script {{quoted}} -Variable psaNamedValue -Mode Read -Action {}
            """), ct);
        var projected = new List<BreakpointInfo>();
        await foreach (var item in setup.ReadAllAsync(ct))
        {
            Assert.IsNotType<DebuggerStoppedEvent>(item);
            if (item is BreakpointChangedEvent change)
            {
                Assert.False(change.IsRemoved);
                projected.Add(Assert.IsType<BreakpointInfo>(change.Breakpoint));
            }
            else if (item is ExecutionCompletedEvent completed)
            {
                Assert.Empty(completed.Summary.Errors);
            }
        }

        var command = Assert.Single(projected, row => row.Kind == BreakpointKind.Command);
        var variable = Assert.Single(projected, row => row.Kind == BreakpointKind.Variable);
        Assert.Equal(new BreakpointInfo(command.Id, script, 0, 0, true)
            { Kind = BreakpointKind.Command, Target = "Write-Output", HasCustomAction = true }, command);
        Assert.Equal(new BreakpointInfo(variable.Id, script, 0, 0, true)
            { Kind = BreakpointKind.Variable, Target = "psaNamedValue", Access = VariableBreakpointAccess.Read, HasCustomAction = true }, variable);
        Assert.False(await session.SetLineBreakpointConditionAsync(command.Id, "$false", ct));
        Assert.False(await session.SetLineBreakpointConditionAsync(variable.Id, "$false", ct));
        var reviewed = Assert.IsAssignableFrom<BreakpointEditContext>(session.CaptureBreakpointEditContext(null));
        Assert.False(await session.TrySetNamedBreakpointPolicyAsync(command, "$true", new(BreakpointHitMode.Exactly, 2), reviewed, ct));
        Assert.True(await session.SetBreakpointEnabledAsync(command.Id, false, ct));
        Assert.Contains(command with { Enabled = false }, session.GetBreakpointSnapshot());
        Assert.True(await session.SetBreakpointEnabledAsync(command.Id, true, ct));

        var events = await ExecuteFileAsync(session, script, ct);
        var stop = await ReadStopAsync(events, ct);
        Assert.Equal(5, stop.Line);
        Assert.Equal(command with { HitCount = 2 }, Assert.Single(stop.Breakpoints));
        Assert.Contains(command with { HitCount = 2 }, session.GetBreakpointSnapshot());
        Assert.Contains(variable with { HitCount = 1 }, session.GetBreakpointSnapshot());
        await session.ResumeDebuggerAsync(DebugResumeActionKind.Continue, ct);
        Assert.Equal(new object[] { 9, "stop" }, (await AssertCompletedAsync(events, ct)).OutputObjects);
    }

    [Theory]
    [InlineData(BreakpointKind.Command, VariableBreakpointAccess.Write, "Write-Outpu?", "$reading -eq 2", 2, 4, 3)]
    [InlineData(BreakpointKind.Variable, VariableBreakpointAccess.Write, "reading", "$reading -eq 2", 2, 3, 3)]
    [InlineData(BreakpointKind.Variable, VariableBreakpointAccess.Read, "reading", "$reading -eq 2", 2, 4, 3)]
    [InlineData(BreakpointKind.Variable, VariableBreakpointAccess.ReadWrite, "reading", "$reading -eq 2", 4, 4, 6)]
    public async Task NamedStopRulesUseTheNativeHitAndMatchTheExactReviewedDefinition(BreakpointKind kind,
        VariableBreakpointAccess access, string target, string expression, int matchingHit, int matchingLine, int totalHits)
    {
        using var timeout = CreateTimeout();
        var ct = timeout.Token;
        using var scripts = new ScriptDirectory();
        const string body = """
            $reading = 1
            Write-Output $reading
            $reading = 2
            Write-Output $reading
            $reading = 3
            Write-Output $reading
            """;
        var script = scripts.Write("scoped.ps1", body);
        var other = scripts.Write("other.ps1", body);
        await using var session = new PowerShellSession("named-policy");
        var plain = await session.AddNamedBreakpointAsync(kind, target, access, script, ct);
        var admission = Assert.IsAssignableFrom<BreakpointEditContext>(session.CaptureBreakpointEditContext(null));
        var rule = new BreakpointHitFilter(BreakpointHitMode.Exactly, matchingHit);
        var condition = "$($global:psaNamedConditionVisits++; " + expression + ")";
        await Assert.ThrowsAsync<InvalidOperationException>(() => session.TrySetNamedBreakpointPolicyAsync(plain, "$true; break", rule, admission, ct));
        Assert.Equal(plain, Assert.Single(session.GetBreakpointSnapshot()));
        Assert.True(await session.TrySetNamedBreakpointPolicyAsync(plain, condition, rule, admission, ct));
        Assert.False(await session.TrySetNamedBreakpointPolicyAsync(plain, "$false", null, admission, ct));
        var filtered = plain with { Condition = condition, HitFilter = rule };
        Assert.Equal(filtered, Assert.Single(session.GetBreakpointSnapshot()));

        await AssertCompletedAsync(await session.ExecuteAsync(new ExecutionRequest("$global:psaNamedConditionVisits = 0"), ct), ct);
        await AssertCompletedAsync(await ExecuteFileAsync(session, other, ct), ct);
        Assert.Equal(filtered, Assert.Single(session.GetBreakpointSnapshot()));
        var events = await ExecuteFileAsync(session, script, ct);
        var stop = await ReadStopAsync(events, ct);
        Assert.Equal((script, matchingLine), (stop.ScriptPath, stop.Line));
        Assert.Equal(filtered with { HitCount = matchingHit }, Assert.Single(stop.Breakpoints));
        await session.ResumeDebuggerAsync(DebugResumeActionKind.Continue, ct);
        Assert.Equal(new object[] { 1, 2, 3 }, (await AssertCompletedAsync(events, ct)).OutputObjects);
        Assert.Equal(totalHits, Assert.Single(session.GetBreakpointSnapshot()).HitCount);
        var visits = await AssertCompletedAsync(await session.ExecuteAsync(new ExecutionRequest("$global:psaNamedConditionVisits"), ct), ct);
        Assert.Equal(1, Assert.Single(visits.OutputObjects));

        Assert.False(await session.TrySetNamedBreakpointPolicyAsync(filtered, null, null, admission, ct));
        var newAdmission = Assert.IsAssignableFrom<BreakpointEditContext>(session.CaptureBreakpointEditContext(null));
        Assert.True(await session.TrySetNamedBreakpointPolicyAsync(filtered, null, null, newAdmission, ct));
        Assert.Equal(plain, Assert.Single(session.GetBreakpointSnapshot()));
    }

    [Fact]
    public async Task InvalidNamedBreakpointsAreRejectedBeforeRegistration()
    {
        using var timeout = CreateTimeout();
        var ct = timeout.Token;
        await using var session = new PowerShellSession("invalid-breakpoints");
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>("kind",
            () => session.AddNamedBreakpointAsync(BreakpointKind.Line, "target", cancellationToken: ct));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>("access",
            () => session.AddNamedBreakpointAsync(BreakpointKind.Variable, "target", (VariableBreakpointAccess)42, cancellationToken: ct));
        foreach (var (kind, target) in new (BreakpointKind, string)[]
        {
            (BreakpointKind.Command, " "),
            (BreakpointKind.Command, "[invalid"),
            (BreakpointKind.Variable, "$"),
            (BreakpointKind.Variable, "$script:target"),
            (BreakpointKind.Variable, "$target.Property")
        })
        {
            await Assert.ThrowsAsync<ArgumentException>("target",
                () => session.AddNamedBreakpointAsync(kind, target, cancellationToken: ct));
        }
        Assert.Empty(session.GetBreakpointSnapshot());
    }

    [Fact]
    public async Task GlobalCommandBreakpointOnlyHitsWhenTheUserRunsThePrompt()
    {
        using var timeout = CreateTimeout();
        var ct = timeout.Token;
        await using var session = new PowerShellSession("prompt-breakpoint");
        var command = await session.AddNamedBreakpointAsync(BreakpointKind.Command, "prompt", cancellationToken: ct);

        Assert.NotEmpty(await session.GetPromptTextAsync(ct).WaitAsync(ct));
        Assert.Equal(command, Assert.Single(session.GetBreakpointSnapshot()));
        var events = await session.ExecuteAsync(new ExecutionRequest("prompt"), ct);
        Assert.Equal(command with { HitCount = 1 }, Assert.Single((await ReadStopAsync(events, ct)).Breakpoints));
        await session.ResumeDebuggerAsync(DebugResumeActionKind.Continue, ct);
        await AssertCompletedAsync(events, ct);
    }

    [Fact]
    public async Task BackgroundQueriesDoNotRunConsoleAuthoredBreakpointActions()
    {
        using var timeout = CreateTimeout();
        var ct = timeout.Token;
        await using var session = new PowerShellSession("background-action-breakpoint");
        var setup = await session.ExecuteAsync(new ExecutionRequest("""
            $global:psaPromptHits = 0
            $null = Set-PSBreakpoint -Command prompt -Action { $global:psaPromptHits++ }
            """), ct);
        await AssertCompletedAsync(setup, ct);

        Assert.NotEmpty(await session.GetPromptTextAsync(ct).WaitAsync(ct));
        Assert.Equal(0, Assert.Single(session.GetBreakpointSnapshot()).HitCount);
        var events = await session.ExecuteAsync(new ExecutionRequest("prompt; $global:psaPromptHits"), ct);
        var completed = await AssertCompletedAsync(events, ct);
        Assert.Equal(1, completed.OutputObjects[^1]);
        Assert.Equal(1, Assert.Single(session.GetBreakpointSnapshot()).HitCount);
    }

    private static CancellationTokenSource CreateTimeout()
    {
        var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        return timeout;
    }

    private static Task<ChannelReader<SessionEvent>> ExecuteFileAsync(IPowerShellSession session, string path, CancellationToken ct) =>
        session.ExecuteAsync(new ExecutionRequest($"& {Quote(path)}", ExecutionKind.File, SourcePath: path), ct);

    private static async Task<DebugStopInfo> ReadStopAsync(ChannelReader<SessionEvent> events, CancellationToken ct) =>
        Assert.IsType<DebuggerStoppedEvent>(await ReadStopOrCompletionAsync(events, ct)).StopInfo;

    private static async Task<ExecutionSummary> AssertCompletedAsync(ChannelReader<SessionEvent> events, CancellationToken ct)
    {
        var summary = Assert.IsType<ExecutionCompletedEvent>(await ReadStopOrCompletionAsync(events, ct)).Summary;
        Assert.Empty(summary.Errors);
        return summary;
    }

    private static async Task<SessionEvent> ReadStopOrCompletionAsync(ChannelReader<SessionEvent> events, CancellationToken ct)
    {
        await foreach (var item in events.ReadAllAsync(ct))
        {
            if (item is DebuggerStoppedEvent or ExecutionCompletedEvent)
            {
                return item;
            }
        }
        throw new InvalidOperationException("Execution ended without a debugger stop or completion event.");
    }

    private static string Quote(string path) => $"'{path.Replace("'", "''", StringComparison.Ordinal)}'";

    private sealed class ScriptDirectory : IDisposable
    {
        private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("psa-named-breakpoints-");

        public string Write(string name, string body)
        {
            var path = Path.Combine(_directory.FullName, name);
            File.WriteAllText(path, body);
            return path;
        }

        public void Dispose() => _directory.Delete(recursive: true);
    }
}
