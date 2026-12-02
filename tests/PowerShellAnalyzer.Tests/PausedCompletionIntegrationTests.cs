using System.Threading.Channels;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Application.Services;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class PausedCompletionIntegrationTests
{
    [Fact]
    public async Task VerifiedCallerCompletesOnlyItsStoredVariablesMembersAndKeys()
    {
        using var timeout = CreateTimeout();
        var token = timeout.Token;
        await using var session = new PowerShellSession("caller-completion");
        var reader = await StartFixtureAsync(session, token);
        var stop = await ReadStopAsync(reader, token);
        var caller = Assert.Single(stop.CallStack, frame => frame.FunctionName == "Invoke-PausedCompletionCaller");
        Assert.True(caller.HasVerifiedLocalScope);

        const string prefix = "$psaPausedValue.In";
        const string tail = "; $global:psaPausedDraftRan = $true";
        var item = Assert.Single(await session.CompletePausedCallerAsync(stop, caller, prefix + tail, prefix.Length,
            cancellationToken: token));
        Assert.Equal("InnerCaller", item.CompletionText);
        Assert.Equal(CompletionKind.Property, item.Kind);
        Assert.Equal("$psaPausedValue.InnerCaller" + tail,
            new CommandTextEditService().ApplyCompletion(prefix + tail, item, prefix.Length).Text);

        const string variable = "$psaPausedCallerM";
        var local = Assert.Single(await session.CompletePausedCallerAsync(stop, caller, variable, variable.Length,
            cancellationToken: token));
        Assert.Equal("$psaPausedCallerMap", local.CompletionText);
        Assert.Equal(CompletionKind.Variable, local.Kind);
        const string key = "$psaPausedCallerMap[";
        var storedKey = Assert.Single(await session.CompletePausedCallerAsync(stop, caller, key + "]" + tail, key.Length,
            cancellationToken: token));
        Assert.Equal("'Caller Key'", storedKey.CompletionText);
        Assert.Equal((key.Length, 0), (storedKey.ReplacementIndex, storedKey.ReplacementLength));
        Assert.Empty(await session.CompletePausedCallerAsync(stop, caller, "Get-Pro", 7, cancellationToken: token));
        Assert.Empty(await session.CompletePausedCallerAsync(stop, caller, "$psaPausedLocal", "$psaPausedLocal".Length,
            cancellationToken: token));
        Assert.Empty(await session.CompletePausedCallerAsync(stop, caller with { }, prefix, prefix.Length,
            cancellationToken: token));
        Assert.False(reader.TryRead(out _));

        await session.ResumeDebuggerAsync(DebugResumeActionKind.Continue, token);
        await ReadStopAsync(reader, token);
        Assert.Empty(await session.CompletePausedCallerAsync(stop, caller, prefix, prefix.Length, cancellationToken: token));
        await session.ResumeDebuggerAsync(DebugResumeActionKind.Continue, token);
        var completed = Assert.Single((await DrainAsync(reader, token)).OfType<ExecutionCompletedEvent>());
        Assert.Empty(completed.Summary.Errors);
        Assert.Equal(false, Assert.Single(completed.Summary.OutputObjects));
    }

    [Fact]
    public async Task CompletesInStoppedLeafWithExactSpansWithoutSubmittingDraftOrResuming()
    {
        using var timeout = CreateTimeout();
        var token = timeout.Token;
        await using var session = new PowerShellSession("paused-completion");
        await NamedArgumentCompletionTests.InstallAdjacentReplacementCompleterAsync(session, token);
        var reader = await StartFixtureAsync(session, token);
        var first = await ReadStopAsync(reader, token);
        Assert.Equal("Invoke-PausedCompletionLeaf", first.CallStack[0].FunctionName);
        Assert.Contains(first.CallStack, frame => frame.FunctionName == "Invoke-PausedCompletionCaller");

        const string prefix = "$psaPausedValue.In";
        const string draft = prefix + " | Out-String; $global:psaPausedDraftRan = $true; continue";
        var candidates = await session.CompletePausedDebuggerAsync(first, draft, prefix.Length, token);
        var item = Assert.Single(candidates, candidate => candidate.CompletionText == "InnerFirst");
        Assert.DoesNotContain(candidates, candidate => candidate.CompletionText == "InnerCaller");
        Assert.Equal(CompletionKind.Property, item.Kind);
        Assert.Equal("$psaPausedValue.".Length, item.ReplacementIndex);
        Assert.Equal(2, item.ReplacementLength);

        const string named = "Get-Command -CommandType ";
        const string adjacent = named + "-Name Get-Item";
        var namedItem = Assert.Single(await session.CompletePausedDebuggerAsync(first, adjacent, named.Length, token),
            candidate => candidate.CompletionText == "Cmdlet");
        Assert.Equal(named.Length, namedItem.ReplacementIndex);
        Assert.Equal(0, namedItem.ReplacementLength);
        Assert.False(namedItem.IsBlockedAtCaret(named.Length));
        Assert.Equal(named + "Cmdlet -Name Get-Item",
            new CommandTextEditService().ApplyCompletion(adjacent, namedItem, named.Length).Text);
        var occupiedItem = Assert.Single(await session.CompletePausedDebuggerAsync(first, named + "Function", named.Length, token),
            candidate => candidate.CompletionText == "Cmdlet");
        Assert.True(occupiedItem.IsBlockedAtCaret(named.Length));
        const string replacementLead = "Get-PsaSpacing -Value ";
        const string replacementDraft = replacementLead + "'Abc'-Name keep";
        var replacementCaret = replacementLead.Length + 2;
        var replacementChoices = await session.CompletePausedDebuggerAsync(first, replacementDraft, replacementCaret, token);
        Assert.Equal(["Bare", "'quoted'"], replacementChoices.Where(item => !item.IsBlockedAtCaret(replacementCaret))
            .Select(item => item.CompletionText));
        var bare = replacementChoices[0];
        Assert.Equal(replacementLead.Length, bare.ReplacementIndex);
        Assert.Equal(5, bare.ReplacementLength);
        Assert.Equal(replacementLead + "Bare -Name keep",
            new CommandTextEditService().ApplyCompletion(replacementDraft, bare, replacementCaret).Text);

        var variables = await session.CompletePausedDebuggerAsync(first, "$psaPausedLoc", "$psaPausedLoc".Length, token);
        Assert.Contains(variables, candidate => candidate.CompletionText == "$psaPausedLocalMarker" &&
            candidate.Kind == CompletionKind.Variable);
        const string splat = "Get-Item @";
        const string splatTail = " | Out-String # keep";
        var splatItem = Assert.Single(await session.CompletePausedDebuggerAsync(first, splat + splatTail, splat.Length, token),
            candidate => candidate is { CompletionText: "@psaPausedLocalMarker", Kind: CompletionKind.Variable });
        Assert.Equal((splat.Length - 1, 1), (splatItem.ReplacementIndex, splatItem.ReplacementLength));
        Assert.Equal(splat[..^1] + "@psaPausedLocalMarker" + splatTail,
            new CommandTextEditService().ApplyCompletion(splat + splatTail, splatItem, splat.Length).Text);
        await session.CompletePausedDebuggerAsync(first, "continue", "continue".Length, token);
        Assert.Empty(await session.CompleteAsync(prefix, prefix.Length, token));
        Assert.False(reader.TryRead(out _));

        // A Debug Console execution refreshes scope data without ending this stop.
        var summary = await session.ExecuteDebuggerCommandAsync("$psaPausedLocalMarker", cancellationToken: token);
        Assert.Contains("first", summary.OutputObjects);
        Assert.Contains(await session.CompletePausedDebuggerAsync(first, draft, prefix.Length, token),
            candidate => candidate.CompletionText == "InnerFirst");

        await session.ResumeDebuggerAsync(DebugResumeActionKind.Continue, token);
        var second = await ReadStopAsync(reader, token);
        Assert.Equal(first.Line, second.Line);
        Assert.NotSame(first, second);
        Assert.Empty(await session.CompletePausedDebuggerAsync(first, draft, prefix.Length, token));
        var next = await session.CompletePausedDebuggerAsync(second, draft, prefix.Length, token);
        Assert.Contains(next, candidate => candidate.CompletionText == "InnerSecond");
        Assert.DoesNotContain(next, candidate => candidate.CompletionText == "InnerFirst");

        await session.ResumeDebuggerAsync(DebugResumeActionKind.Continue, token);
        var completed = Assert.Single((await DrainAsync(reader, token)).OfType<ExecutionCompletedEvent>());
        Assert.Empty(completed.Summary.Errors);
        Assert.Equal(false, Assert.Single(completed.Summary.OutputObjects));
        Assert.Empty(await session.CompletePausedDebuggerAsync(second, draft, prefix.Length, token));
        Assert.Contains(await session.CompleteAsync("Get-Pro", 7, token), candidate => candidate.CompletionText == "Get-Process");
    }

    [Fact]
    public async Task ResumeInvalidatesBothRunningAndQueuedCompletions()
    {
        using var timeout = CreateTimeout();
        var token = timeout.Token;
        using var gate = new PausedCompletionGate();
        await using var session = new PowerShellSession("paused-completion-lifetime");
        await using var otherSession = new PowerShellSession("different-session");
        var setup = await session.ExecuteAsync(new ExecutionRequest(gate.Script), token);
        Assert.Empty(Assert.Single((await DrainAsync(setup, token)).OfType<ExecutionCompletedEvent>()).Summary.Errors);

        var reader = await StartFixtureAsync(session, token);
        var otherReader = await StartFixtureAsync(otherSession, token);
        var first = await ReadStopAsync(reader, token);
        var otherStop = await ReadStopAsync(otherReader, token);
        Assert.Equal(first.Line, otherStop.Line);
        Assert.Empty(await otherSession.CompletePausedDebuggerAsync(first, "Get-Pro", 7, token));

        var running = session.CompletePausedDebuggerAsync(first, PausedCompletionGate.Draft, PausedCompletionGate.Draft.Length, token);
        Task<IReadOnlyList<CompletionItem>> queued;
        try
        {
            await gate.WaitUntilEnteredAsync(token);
            queued = session.CompletePausedDebuggerAsync(first, "Get-Pro", 7, token);
            Assert.False(queued.IsCompleted);
            await session.ResumeDebuggerAsync(DebugResumeActionKind.Continue, token);
        }
        finally
        {
            gate.Release();
        }

        Assert.Empty(await running);
        Assert.Empty(await queued);
        var second = await ReadStopAsync(reader, token);
        Assert.Contains(await session.CompletePausedDebuggerAsync(second, "Get-Pro", 7, token),
            candidate => candidate.CompletionText == "Get-Process");
    }

    [Theory]
    [InlineData("cancel")]
    [InlineData("continue")]
    [InlineData("stop")]
    [InlineData("dispose")]
    public async Task RetiringALocalCompletionDoesNotWaitForItsCooperativeCompleter(string action)
    {
        using var timeout = CreateTimeout();
        var token = timeout.Token;
        using var gate = new PausedCompletionGate();
        await using var session = new PowerShellSession("cancel-paused-completion");
        var setup = await session.ExecuteAsync(new ExecutionRequest(gate.Script), token);
        Assert.Empty(Assert.Single((await DrainAsync(setup, token)).OfType<ExecutionCompletedEvent>()).Summary.Errors);
        var reader = await StartFixtureAsync(session, token);
        var first = await ReadStopAsync(reader, token);
        using var request = CancellationTokenSource.CreateLinkedTokenSource(token);
        var completion = session.CompletePausedDebuggerAsync(first, PausedCompletionGate.Draft,
            PausedCompletionGate.Draft.Length, request.Token);
        try
        {
            await gate.WaitUntilEnteredAsync(token);
            switch (action)
            {
                case "cancel":
                    request.Cancel();
                    await Assert.ThrowsAnyAsync<OperationCanceledException>(() => completion);
                    var items = await session.CompletePausedDebuggerAsync(first, "Get-Pro", 7, token)
                        .WaitAsync(TimeSpan.FromSeconds(4), token);
                    Assert.Contains(items, row => row.CompletionText == "Get-Process");
                    Assert.False(reader.TryRead(out _));
                    break;
                case "continue":
                    Assert.True(await session.TryResumeDebuggerAsync(DebugResumeActionKind.Continue, first.StopId, token));
                    Assert.Empty(await completion.WaitAsync(TimeSpan.FromSeconds(4), token));
                    var second = await ReadStopAsync(reader, token).WaitAsync(TimeSpan.FromSeconds(4), token);
                    Assert.NotEqual(first.StopId, second.StopId);
                    Assert.Equal(first.Line, second.Line);
                    break;
                default:
                    if (action == "dispose")
                        await session.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(4), token);
                    else
                        await session.StopAsync(token);
                    Assert.Empty(await completion.WaitAsync(TimeSpan.FromSeconds(4), token));
                    var completed = Assert.Single((await DrainAsync(reader, token).WaitAsync(TimeSpan.FromSeconds(4), token))
                        .OfType<ExecutionCompletedEvent>());
                    Assert.True(completed.Summary.WasStopped);
                    break;
            }
            Assert.False(gate.ReturnedNormally);
        }
        finally
        {
            gate.Release();
        }
    }

    private static CancellationTokenSource CreateTimeout()
    {
        var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        return timeout;
    }

    private static async Task<ChannelReader<SessionEvent>> StartFixtureAsync(PowerShellSession session, CancellationToken token)
    {
        Assert.NotNull(await session.ToggleLineBreakpointAsync(PausedCompletionFixture.Path, PausedCompletionFixture.Line,
            cancellationToken: token));
        var path = PausedCompletionFixture.Path;
        return await session.ExecuteAsync(new ExecutionRequest($"& '{path.Replace("'", "''", StringComparison.Ordinal)}'",
            ExecutionKind.File, "nested debug", path), token);
    }

    private static async Task<DebugStopInfo> ReadStopAsync(ChannelReader<SessionEvent> reader, CancellationToken token)
    {
        await foreach (var item in reader.ReadAllAsync(token))
        {
            if (item is DebuggerStoppedEvent stopped)
            {
                return stopped.StopInfo;
            }

            if (item is ExecutionCompletedEvent completed)
            {
                Assert.Empty(completed.Summary.Errors);
            }
        }

        throw new InvalidOperationException("The fixture completed without reaching the breakpoint.");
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
}

internal static class PausedCompletionFixture
{
    public static readonly string Path = TestPaths.GetFixturePath("PausedCompletion", "nested.ps1");
    public const int Line = 4;
}

internal sealed class PausedCompletionGate : IDisposable
{
    public const string Draft = "Invoke-PsaCompletionGate -Choice ga";
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("psa-paused-completion-");
    private string EnteredPath => Path.Combine(_directory.FullName, "entered");
    private string ReleasePath => Path.Combine(_directory.FullName, "release");
    private string ReturnedPath => Path.Combine(_directory.FullName, "returned");
    public bool IsEntered => File.Exists(EnteredPath);
    public bool ReturnedNormally => File.Exists(ReturnedPath);

    public string WaitScript => $$"""
        if (![System.IO.File]::Exists('{{Quote(EnteredPath)}}')) {
            [System.IO.File]::WriteAllText('{{Quote(EnteredPath)}}', 'entered')
            $deadline = [Environment]::TickCount64 + 12000
            while (![System.IO.File]::Exists('{{Quote(ReleasePath)}}') -and [Environment]::TickCount64 -lt $deadline) {
                Start-Sleep -Milliseconds 15
            }
            [System.IO.File]::WriteAllText('{{Quote(ReturnedPath)}}', 'finished')
        }
        """;

    public string Script => $$"""
        function global:Invoke-PsaCompletionGate { param($Choice) }
        Register-ArgumentCompleter -CommandName Invoke-PsaCompletionGate -ParameterName Choice -ScriptBlock {
            {{WaitScript}}
            'gate-candidate'
        }
        """;

    public async Task WaitUntilEnteredAsync(CancellationToken token)
    {
        while (!IsEntered)
        {
            await Task.Delay(20, token);
        }
    }

    public void Release() => File.WriteAllText(ReleasePath, "release");

    public void Dispose() => _directory.Delete(recursive: true);

    private static string Quote(string path) => path.Replace("'", "''", StringComparison.Ordinal);
}
