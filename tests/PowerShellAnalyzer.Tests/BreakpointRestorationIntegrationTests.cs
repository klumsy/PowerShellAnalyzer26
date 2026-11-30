using System.Threading.Channels;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class BreakpointRestorationIntegrationTests
{
    [Fact]
    public async Task RestoredConditionUsesResolvedLineAndActualScopeOnFirstExecution()
    {
        using var timeout = CreateTimeout();
        var ct = timeout.Token;
        using var script = new WorkspaceScript("foreach ($item in 1..3) {\n    $item\n}");
        await using IPowerShellSession session = new PowerShellSession("restore-condition");
        var prior = await session.AddLineBreakpointAsync(script.Path, 2, ct);
        Assert.True(await session.RemoveBreakpointAsync(prior.Id, ct));

        const string condition = "$item -eq 2";
        var restored = await session.RestoreWorkspaceBreakpointAsync(
            new(session.Name, BreakpointKind.Line, script.Path, 5, 5, true, Condition: condition), boundLine: 2, cancellationToken: ct);
        Assert.NotEqual(prior.Id, restored.Id);
        Assert.Equal(new BreakpointInfo(restored.Id, script.Path, 2, 5, true)
            { Condition = condition, IsWorkspaceOwned = true }, restored);
        Assert.Equal(restored, Assert.Single(session.GetBreakpointSnapshot()));

        var events = await script.ExecuteAsync(session, ct);
        var stop = Assert.IsType<DebuggerStoppedEvent>(await ReadStopOrCompletionAsync(events, ct)).StopInfo;
        Assert.Equal(2, stop.Line);
        Assert.Contains(stop.Locals, local => local.Name == "item" && local.DisplayValue == "2");
        Assert.Equal(restored with { HitCount = 2 }, Assert.Single(stop.Breakpoints));
        await session.ResumeDebuggerAsync(DebugResumeActionKind.Continue, ct);
        Assert.Equal(new object[] { 1, 2, 3 }, (await ReadCompletionAsync(events, ct)).OutputObjects);
    }

    [Fact]
    public async Task RestoredTracepointCapturesItsFirstHitWithoutStopping()
    {
        using var timeout = CreateTimeout();
        var ct = timeout.Token;
        using var script = new WorkspaceScript("$answer = 42\n$answer");
        await using IPowerShellSession session = new PowerShellSession("restore-trace");
        var tracepoint = new TracepointInfo("first hit", ["$answer"]);
        var restored = await session.RestoreWorkspaceBreakpointAsync(
            new(session.Name, BreakpointKind.Line, script.Path, 2, 0, true, Tracepoint: tracepoint), 2, ct);
        Assert.True(restored.IsWorkspaceOwned);
        Assert.False(restored.HasCustomAction);
        Assert.Equal(tracepoint.Message, restored.Tracepoint?.Message);
        Assert.Equal(tracepoint.Variables, restored.Tracepoint?.Variables);

        var events = await script.ExecuteAsync(session, ct);
        TracepointHitEvent? captured = null;
        await foreach (var item in events.ReadAllAsync(ct))
        {
            Assert.IsNotType<DebuggerStoppedEvent>(item);
            if (item is TracepointHitEvent hit)
            {
                Assert.Null(captured);
                captured = hit;
            }
            if (item is ExecutionCompletedEvent completed)
            {
                Assert.Empty(completed.Summary.Errors);
                Assert.Equal(42, Assert.Single(completed.Summary.OutputObjects));
            }
        }

        var observed = Assert.IsType<TracepointHitEvent>(captured).Hit;
        Assert.Equal((restored.Id, 1, script.Path, 2, tracepoint.Message),
            (observed.BreakpointId, observed.HitCount, observed.Path, observed.Line, observed.Message));
        Assert.Equal("42", Assert.Single(observed.Values).DisplayValue);
    }

    [Fact]
    public async Task UnresolvedLineStaysNativelyDisabledUntilTheAppSuppliesABinding()
    {
        using var timeout = CreateTimeout();
        var ct = timeout.Token;
        using var script = new WorkspaceScript("'first'\n'second'");
        await using IPowerShellSession session = new PowerShellSession("restore-unbound");
        var restored = await session.RestoreWorkspaceBreakpointAsync(
            new(session.Name, BreakpointKind.Line, script.Path, 1, 0, true, Condition: "$true"), cancellationToken: ct);
        Assert.True(restored.IsWorkspaceOwned);
        Assert.True(restored.IsBindingSuppressed);
        Assert.True(restored.Enabled);

        var native = await session.ExecuteAsync(new ExecutionRequest($"(Get-PSBreakpoint -Id {restored.Id}).Enabled"), ct);
        Assert.False(Assert.IsType<bool>(Assert.Single((await ReadCompletionAsync(native, ct)).OutputObjects)));
        Assert.Equal(new object[] { "first", "second" }, (await ReadCompletionAsync(await script.ExecuteAsync(session, ct), ct)).OutputObjects);
        Assert.Equal(restored, Assert.Single(session.GetBreakpointSnapshot()));

        Assert.True(await session.SetBreakpointEnabledAsync(restored.Id, false, ct));
        Assert.Equal(restored with { Enabled = false }, Assert.Single(session.GetBreakpointSnapshot()));
        var enable = await session.ExecuteAsync(new ExecutionRequest($"(Enable-PSBreakpoint -Id {restored.Id} -PassThru).Enabled"), ct);
        Assert.False(Assert.IsType<bool>(Assert.Single((await ReadCompletionAsync(enable, ct)).OutputObjects)));
        Assert.Equal(restored, Assert.Single(session.GetBreakpointSnapshot()));

        var events = await script.ExecuteAsync(session, ct, [new(restored.Id, 2)]);
        var stop = Assert.IsType<DebuggerStoppedEvent>(await ReadStopOrCompletionAsync(events, ct)).StopInfo;
        Assert.Equal(restored with { IsBindingSuppressed = false, Line = 2, HitCount = 1 }, Assert.Single(stop.Breakpoints));
        await session.ResumeDebuggerAsync(DebugResumeActionKind.Continue, ct);
        await ReadCompletionAsync(events, ct);
    }

    [Theory]
    [InlineData("${psa named value}", "psa named value", VariableBreakpointAccess.Read, 2)]
    [InlineData("${$psa`{name`}`` value}", "$psa{name}` value", VariableBreakpointAccess.Read, 2)]
    [InlineData("${psa named value}", "psa named value", null, 1)]
    public async Task RestoredNamedBreakpointsPreserveScopeModeAndDisabledState(
        string reference, string name, VariableBreakpointAccess? access, int expectedLine)
    {
        using var timeout = CreateTimeout();
        var ct = timeout.Token;
        using var script = new WorkspaceScript($"{reference} = 7\nWrite-Output {reference}");
        using var otherScript = new WorkspaceScript($"{reference} = 8\nWrite-Output {reference}");
        await using IPowerShellSession session = new PowerShellSession("restore-named");
        var original = await session.AddNamedBreakpointAsync(BreakpointKind.Variable, reference,
            access ?? VariableBreakpointAccess.Write, script.Path, ct);
        Assert.Equal(name, original.Target);
        Assert.True(original.IsWorkspaceOwned);
        Assert.True(await session.RemoveBreakpointAsync(original.Id, ct));

        var variable = await session.RestoreWorkspaceBreakpointAsync(
            new(session.Name, BreakpointKind.Variable, script.Path, 0, 0, true, original.Target, access), cancellationToken: ct);
        Assert.NotEqual(original.Id, variable.Id);
        Assert.Equal(original with { Id = variable.Id }, variable);
        var command = await session.RestoreWorkspaceBreakpointAsync(
            new(session.Name, BreakpointKind.Command, null, 0, 0, false, "Write-Outpu?"), cancellationToken: ct);
        Assert.Equal(new BreakpointInfo(command.Id, string.Empty, 0, 0, false)
            { Kind = BreakpointKind.Command, Target = "Write-Outpu?", IsWorkspaceOwned = true }, command);
        await ReadCompletionAsync(await otherScript.ExecuteAsync(session, ct), ct);

        var events = await script.ExecuteAsync(session, ct);
        var stop = Assert.IsType<DebuggerStoppedEvent>(await ReadStopOrCompletionAsync(events, ct)).StopInfo;
        Assert.Equal(expectedLine, stop.Line);
        Assert.Equal(variable with { HitCount = 1 }, Assert.Single(stop.Breakpoints));
        await session.ResumeDebuggerAsync(DebugResumeActionKind.Continue, ct);
        Assert.Equal(7, Assert.Single((await ReadCompletionAsync(events, ct)).OutputObjects));
        Assert.Contains(command, session.GetBreakpointSnapshot());

        Assert.True(await session.SetBreakpointEnabledAsync(command.Id, true, ct));
        events = await otherScript.ExecuteAsync(session, ct);
        stop = Assert.IsType<DebuggerStoppedEvent>(await ReadStopOrCompletionAsync(events, ct)).StopInfo;
        Assert.Equal(command with { Enabled = true, HitCount = 1 }, Assert.Single(stop.Breakpoints));
        await session.ResumeDebuggerAsync(DebugResumeActionKind.Continue, ct);
        await ReadCompletionAsync(events, ct);
    }

    [Fact]
    public async Task RestorationWhilePausedPublishesOnlyTheFinalOwnedState()
    {
        using var timeout = CreateTimeout();
        var ct = timeout.Token;
        using var script = new WorkspaceScript("1\n2");
        await using IPowerShellSession session = new PowerShellSession("restore-paused");
        await session.AddLineBreakpointAsync(script.Path, 1, ct);
        var events = await script.ExecuteAsync(session, ct);
        Assert.IsType<DebuggerStoppedEvent>(await ReadStopOrCompletionAsync(events, ct));

        var saved = new SavedWorkspaceBreakpoint(session.Name, BreakpointKind.Line, script.Path, 2, 0, false);
        await Assert.ThrowsAsync<ArgumentException>(() =>
            session.RestoreWorkspaceBreakpointAsync(saved with { Tracepoint = new("invalid", ["$script:scoped"]) }, 2, ct));
        var restored = await session.RestoreWorkspaceBreakpointAsync(saved with { Tracepoint = new("disabled", []) }, 2, ct);
        Assert.True(restored.IsWorkspaceOwned);
        Assert.False(restored.Enabled);
        Assert.Equal("disabled", restored.Tracepoint?.Message);
        var changed = Assert.IsType<BreakpointChangedEvent>(await events.ReadAsync(ct));
        Assert.False(changed.IsRemoved);
        Assert.Equal(restored, changed.Breakpoint);

        await session.ResumeDebuggerAsync(DebugResumeActionKind.Continue, ct);
        var completed = false;
        await foreach (var item in events.ReadAllAsync(ct))
        {
            Assert.IsNotType<BreakpointChangedEvent>(item);
            Assert.IsNotType<TracepointHitEvent>(item);
            Assert.IsNotType<DebuggerStoppedEvent>(item);
            if (item is ExecutionCompletedEvent completion)
            {
                Assert.Empty(completion.Summary.Errors);
                completed = true;
            }
        }
        Assert.True(completed);
    }

    [Fact]
    public async Task ConsoleBreakpointsStayTransientEvenWhenEditedThroughTheApp()
    {
        using var timeout = CreateTimeout();
        var ct = timeout.Token;
        using var script = new WorkspaceScript("1\n2\n3\n4");
        await using IPowerShellSession session = new PowerShellSession("restore-ownership");
        var events = await session.ExecuteAsync(new ExecutionRequest($$"""
            $null = Set-PSBreakpoint -Script {{script.QuotedPath}} -Line 1
            $null = Set-PSBreakpoint -Script {{script.QuotedPath}} -Line 2 -Action { break }
            $null = Set-PSBreakpoint -Command Write-Output
            """), ct);
        await ReadCompletionAsync(events, ct);
        var console = session.GetBreakpointSnapshot();
        Assert.Equal(3, console.Count);
        Assert.All(console, breakpoint => Assert.False(breakpoint.IsWorkspaceOwned));
        var plain = Assert.Single(console, breakpoint => breakpoint.Line == 1);
        var custom = Assert.Single(console, breakpoint => breakpoint.HasCustomAction);
        Assert.True(await session.SetLineBreakpointConditionAsync(plain.Id, "$false", ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() => session.SetLineBreakpointConditionAsync(custom.Id, "$false", ct));
        Assert.All(session.GetBreakpointSnapshot(), breakpoint => Assert.False(breakpoint.IsWorkspaceOwned));

        var added = await session.AddLineBreakpointAsync(script.Path, 3, ct);
        var toggled = Assert.IsType<BreakpointInfo>(await session.ToggleLineBreakpointAsync(script.Path, 4, cancellationToken: ct));
        var named = await session.AddNamedBreakpointAsync(BreakpointKind.Command, "Get-Item", cancellationToken: ct);
        Assert.True(await session.SetLineBreakpointTracepointAsync(toggled.Id, new TracepointInfo("owned", []), ct));
        Assert.Equal(new[] { added.Id, toggled.Id, named.Id }, session.GetBreakpointSnapshot()
            .Where(item => item.IsWorkspaceOwned).Select(item => item.Id).Order().ToArray());
    }

    [Fact]
    public async Task InvalidDefinitionsLeaveNeitherProjectedNorNativeBreakpointsBehind()
    {
        using var timeout = CreateTimeout();
        var ct = timeout.Token;
        using var script = new WorkspaceScript("42");
        await using IPowerShellSession session = new PowerShellSession("restore-invalid");
        var baseline = await session.AddLineBreakpointAsync(script.Path, 1, ct);
        Assert.True(await session.SetBreakpointEnabledAsync(baseline.Id, false, ct));
        var valid = new SavedWorkspaceBreakpoint(session.Name, BreakpointKind.Line, script.Path, 1, 0, true);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            session.RestoreWorkspaceBreakpointAsync(valid with { Condition = "$true; break" }, 1, ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            session.RestoreWorkspaceBreakpointAsync(valid with { Condition = " " }, 1, ct));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            session.RestoreWorkspaceBreakpointAsync(valid with { Tracepoint = new("invalid", ["$script:scoped"]) }, 1, ct));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            session.RestoreWorkspaceBreakpointAsync(valid with { Condition = "$false", Tracepoint = new("conflicting", []) }, 1, ct));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => session.RestoreWorkspaceBreakpointAsync(valid, 0, ct));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            session.RestoreWorkspaceBreakpointAsync(new(session.Name, BreakpointKind.Command, null, 0, 0, true, "[invalid"), cancellationToken: ct));
        Assert.Equal(baseline with { Enabled = false }, Assert.Single(session.GetBreakpointSnapshot()));

        var native = await session.ExecuteAsync(new ExecutionRequest("@(Get-PSBreakpoint).Count"), ct);
        Assert.Equal(1, Assert.Single((await ReadCompletionAsync(native, ct)).OutputObjects));
        Assert.Equal(42, Assert.Single((await ReadCompletionAsync(await script.ExecuteAsync(session, ct), ct)).OutputObjects));
    }

    private static CancellationTokenSource CreateTimeout()
    {
        var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        return timeout;
    }

    private static async Task<ExecutionSummary> ReadCompletionAsync(ChannelReader<SessionEvent> events, CancellationToken ct)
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

    private sealed class WorkspaceScript : IDisposable
    {
        private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("psa-restore-breakpoint-");

        public WorkspaceScript(string body) => File.WriteAllText(Path, body);

        public string Path => System.IO.Path.Combine(_directory.FullName, "workspace.ps1");
        public string QuotedPath => $"'{Path.Replace("'", "''", StringComparison.Ordinal)}'";

        public Task<ChannelReader<SessionEvent>> ExecuteAsync(IPowerShellSession session, CancellationToken ct,
            IReadOnlyList<LineBreakpointTarget>? targets = null) =>
            session.ExecuteAsync(new ExecutionRequest($"& {QuotedPath}", ExecutionKind.File, SourcePath: Path,
                LineBreakpointTargets: targets), ct);

        public void Dispose() => _directory.Delete(recursive: true);
    }
}
