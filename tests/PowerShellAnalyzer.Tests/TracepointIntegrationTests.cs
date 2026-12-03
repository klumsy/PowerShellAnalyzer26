using System.Threading.Channels;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class TracepointIntegrationTests
{
    [Fact]
    public async Task StoredPathTemplatesLogValuesWithoutStoppingOrInvokingGetters()
    {
        using var files = new ScriptFiles();
        using var timeout = CreateTimeout();
        var ct = timeout.Token;
        await using var session = new PowerShellSession("tracepoint-stored-paths");
        var text = """
            $global:traceGetterCalls = 0
            foreach ($visit in 1..2) {
                $probe = [pscustomobject]@{
                    Data = @(@{ 'west, spare' = [pscustomobject]@{ Reading = $visit }; "station's label" = 'Harbor' })
                }
                Add-Member -InputObject $probe -MemberType ScriptProperty -Name Deferred -Value {
                    $global:traceGetterCalls++; throw 'getter ran'
                }
                Write-Output "sample:$visit"
            }
            "getters:$global:traceGetterCalls"
            """;
        var script = files.Write("stored-paths.ps1", text);
        var line = text.AsSpan(0, text.IndexOf("Write-Output", StringComparison.Ordinal)).Count('\n') + 1;
        var point = await session.AddLineBreakpointAsync(script, line, ct);
        string[] names = ["$probe.Data[0]['west, spare'].Reading", "probe.Data[-1]['station''s label']", "$probe.Deferred", "$probe.Missing"];
        var config = new TracepointInfo("{{relay}} {1}:{0} {2} {3}", names);
        Assert.True(await session.SetLineBreakpointTracepointAsync(point.Id, config, ct));
        Assert.True(await session.SetLineBreakpointTracepointAsync(point.Id, config with { UseCapturePlaceholders = true }, ct));
        var saved = Assert.Single(session.GetBreakpointSnapshot()).Tracepoint;
        Assert.True(saved!.UseCapturePlaceholders);

        foreach (var invalid in new[] { "$probe.ToString()", "$probe.Data[$visit]", "$global:traceGetterCalls", "$($probe)" })
            await Assert.ThrowsAsync<ArgumentException>(() => session.SetLineBreakpointTracepointAsync(point.Id, config with { Variables = [invalid] }, ct));
        await Assert.ThrowsAsync<ArgumentException>(() => session.SetLineBreakpointTracepointAsync(point.Id,
            config with { Message = "{99}", UseCapturePlaceholders = true }, ct));
        Assert.Same(saved, Assert.Single(session.GetBreakpointSnapshot()).Tracepoint);

        var events = await ReadToEndAsync(await session.ExecuteAsync(RunFile(script), ct), ct);
        Assert.DoesNotContain(events, item => item is DebuggerStoppedEvent or ErrorReceivedEvent);
        Assert.Equal(new object[] { "sample:1", "sample:2", "getters:0" }, GetSummary(events).OutputObjects);
        var hits = events.OfType<TracepointHitEvent>().Select(item => item.Hit).ToArray();
        Assert.Equal(new[] { "{relay} Harbor:1 <unavailable> <unavailable>", "{relay} Harbor:2 <unavailable> <unavailable>" }, hits.Select(hit => hit.Message));
        Assert.All(hits, hit =>
        {
            Assert.Equal((point.Id, script, line), (hit.BreakpointId, hit.Path, hit.Line));
            Assert.Equal(names, hit.Values.Select(value => value.Name));
            Assert.True(hit.Values[0].IsAvailable && hit.Values[1].IsAvailable);
            Assert.False(hit.Values[2].IsAvailable || hit.Values[3].IsAvailable);
        });
    }

    [Fact]
    public async Task ATracepointRelocatedByTheNativeDebuggerDoesNotReportTheRequestedLine()
    {
        using var files = new ScriptFiles();
        using var timeout = CreateTimeout();
        var ct = timeout.Token;
        await using var session = new PowerShellSession("tracepoint-exact-location");
        var script = files.Write("trace-location.ps1", "$sample = 42\n\n'actual statement'\n'genuine tracepoint'");
        var relocated = await session.AddLineBreakpointAsync(script, 2, ct);
        var exact = await session.AddLineBreakpointAsync(script, 4, ct);
        Assert.True(await session.SetLineBreakpointTracepointAsync(relocated.Id, new("not on a statement", ["sample"]), ct));
        Assert.True(await session.SetLineBreakpointTracepointAsync(exact.Id, new("exact location", ["sample"]), ct));

        var events = await ReadToEndAsync(await session.ExecuteAsync(RunFile(script), ct), ct);
        Assert.Equal(new object[] { "actual statement", "genuine tracepoint" }, GetSummary(events).OutputObjects);
        Assert.DoesNotContain(events, item => item is DebuggerStoppedEvent or ErrorReceivedEvent);
        Assert.Equal(1, Assert.Single(session.GetBreakpointSnapshot(), item => item.Id == relocated.Id).HitCount);
        var trace = Assert.Single(events.OfType<TracepointHitEvent>()).Hit;
        AssertHit(trace, exact.Id, script, 4, "exact location", "42");
    }

    [Fact]
    public async Task AnUnrelatedNativeActionCannotBeRecordedAsAnAlreadyHitTracepoint()
    {
        using var files = new ScriptFiles();
        using var timeout = CreateTimeout();
        var ct = timeout.Token;
        await using var session = new PowerShellSession("tracepoint-exact-action");
        var script = files.Write("trace-action.ps1", "$sample = 42\n'genuine tracepoint'\n$global:psaTraceObserverCompleted");
        var point = await session.AddLineBreakpointAsync(script, 2, ct);
        Assert.True(await session.SetLineBreakpointTracepointAsync(point.Id, new("exact action", ["sample"]), ct));
        var setup = await session.ExecuteAsync(new ExecutionRequest($$"""
            Set-PSBreakpoint -Script {{Quote(script)}} -Line 3 -Action {
                $observed = Get-PSBreakpoint -Id {{point.Id}}
                if ([PowerShellAnalyzer.PowerShell.PowerShellSession+TracepointAction]::Capture(
                    $observed, $ExecutionContext.SessionState, $?)) {}
                $global:psaTraceObserverCompleted = $true
            } | Out-Null
            """), ct);
        GetSummary(await ReadToEndAsync(setup, ct));

        var events = await ReadToEndAsync(await session.ExecuteAsync(RunFile(script), ct), ct);
        Assert.Equal(new object[] { "genuine tracepoint", true }, GetSummary(events).OutputObjects);
        Assert.DoesNotContain(events, item => item is DebuggerStoppedEvent or ErrorReceivedEvent);
        Assert.Equal(1, Assert.Single(session.GetBreakpointSnapshot(), item => item.Id != point.Id).HitCount);
        AssertHit(Assert.Single(events.OfType<TracepointHitEvent>()).Hit, point.Id, script, 2, "exact action", "42");
    }

    [Fact]
    public async Task StreamsLiteralHitsFromTheActualNestedScopeWithoutTouchingOutputOrObjects()
    {
        using var files = new ScriptFiles();
        using var timeout = CreateTimeout();
        var ct = timeout.Token;
        await using var session = new PowerShellSession("tracepoint-streaming");
        var release = Path.Combine(files.Root, "release");
        var script = files.Write("scope.ps1", $$"""
            class TraceProbe : System.Collections.IEnumerable {
                static [int] $Calls = 0
                [System.Collections.IEnumerator] GetEnumerator() { [TraceProbe]::Calls++; throw 'enumerated' }
                [string] ToString() { [TraceProbe]::Calls++; throw 'formatted' }
            }
            function Invoke-Outer {
                $inherited = 'outer'
                $argument = -1
                function Invoke-Inner {
                    param([int] $argument)
                    Set-Variable dynamicValue 13
                    $nil = $null
                    $probe = [TraceProbe]::new()
                    Add-Member -InputObject $probe -MemberType ScriptProperty -Name Probe -Value {
                        [TraceProbe]::Calls++; throw 'getter'
                    }
                    foreach ($iteration in 1..2) {
                        "body:$argument/$iteration"
                    }
                }
                Invoke-Inner 42
            }
            Invoke-Outer
            while (-not [IO.File]::Exists({{Quote(release)}})) { Start-Sleep -Milliseconds 10 }
            Write-Host 'host'
            "calls:$([TraceProbe]::Calls)"
            """);
        const int bodyLine = 18;
        var breakpoint = await session.AddLineBreakpointAsync(script, bodyLine, ct);
        const string message = "literal $argument $(throw 'must not run')";
        string[] names = ["$argument", "iteration", "inherited", "dynamicValue", "nil", "probe", "missing"];
        Assert.True(await session.SetLineBreakpointTracepointAsync(breakpoint.Id, new(message, names), ct));
        names[0] = "tampered";
        var snapshot = Assert.Single(session.GetBreakpointSnapshot());
        Assert.False(snapshot.HasCustomAction);
        Assert.Equal("$argument", snapshot.Tracepoint!.Variables[0]);

        var reader = await session.ExecuteAsync(RunFile(script), ct);
        var events = new List<SessionEvent>();
        TracepointHit? first = null;
        try
        {
            while (first is null)
            {
                var item = await reader.ReadAsync(ct);
                events.Add(item);
                Assert.IsNotType<DebuggerStoppedEvent>(item);
                Assert.IsNotType<ExecutionCompletedEvent>(item);
                first = (item as TracepointHitEvent)?.Hit;
            }

            Assert.Equal((breakpoint.Id, 1, script, bodyLine, message),
                (first.BreakpointId, first.HitCount, first.Path, first.Line, first.Message));
            Assert.Equal(new TracepointValue("$argument", "System.Int32", "42", true), first.Values[0]);
            Assert.Equal(new TracepointValue("iteration", "System.Int32", "1", true), first.Values[1]);
            Assert.Equal(new TracepointValue("inherited", "System.String", "outer", true), first.Values[2]);
            Assert.Equal(new TracepointValue("dynamicValue", "System.Int32", "13", true), first.Values[3]);
            Assert.Equal(new TracepointValue("nil", "null", "<null>", true), first.Values[4]);
            Assert.Equal(new TracepointValue("probe", "TraceProbe", "<type only>", true), first.Values[5]);
            Assert.False(first.Values[6].IsAvailable);
        }
        finally
        {
            File.WriteAllText(release, "");
        }

        events.AddRange(await ReadToEndAsync(reader, ct));
        var hits = events.OfType<TracepointHitEvent>().Select(item => item.Hit).ToArray();
        Assert.Equal([1, 2], hits.Select(hit => hit.HitCount));
        Assert.Equal(["1", "2"], hits.Select(hit => hit.Values[1].DisplayValue));
        Assert.IsType<TracepointHitEvent>(events[1]);
        var summary = GetSummary(events);
        Assert.Equal(new object[] { "body:42/1", "body:42/2", "calls:0" }, summary.OutputObjects);
        Assert.Equal(["body:42/1", "body:42/2", "host", "calls:0"], events.OfType<ConsoleTextReceivedEvent>().Select(item => item.Text));
        Assert.Equal("host", Assert.Single(events.OfType<InformationReceivedEvent>()).Text);
        Assert.DoesNotContain(events, item => item is WarningReceivedEvent or VerboseReceivedEvent or DebugReceivedEvent);
        Assert.Equal(2, Assert.Single(session.GetBreakpointSnapshot()).HitCount);
    }

    [Fact]
    public async Task DirtyAndSuppressedBindingsKeepTracepointIdentityAndNestedFilePath()
    {
        using var files = new ScriptFiles();
        using var timeout = CreateTimeout();
        var ct = timeout.Token;
        await using var session = new PowerShellSession("tracepoint-source-identity");
        var nested = files.Write("nested.ps1", "$item = 99\n'nested'");
        var saved = $"$item = 7\n'saved'\n& {Quote(nested)}";
        var script = files.Write("saved.ps1", saved);
        var breakpoint = await session.AddLineBreakpointAsync(script, 2, ct, deferBinding: true);
        var nestedBreakpoint = await session.AddLineBreakpointAsync(nested, 2, ct);
        Assert.True(await session.SetLineBreakpointTracepointAsync(breakpoint.Id, new("main", ["item"]), ct));
        Assert.True(await session.SetLineBreakpointTracepointAsync(nestedBreakpoint.Id, new("nested", ["item"]), ct));
        Assert.True(GetBreakpoint(breakpoint.Id).IsBindingSuppressed);
        Assert.True(GetBreakpoint(breakpoint.Id).Enabled);

        var stillSuppressed = await ReadToEndAsync(await session.ExecuteAsync(RunFile(script), ct), ct);
        Assert.Equal(nestedBreakpoint.Id, Assert.Single(stillSuppressed.OfType<TracepointHitEvent>()).Hit.BreakpointId);

        var dirty = await ReadToEndAsync(await session.ExecuteAsync(RunFile(script) with
        {
            FileTextOverride = $"# inserted\n{saved}",
            LineBreakpointTargets = [new(breakpoint.Id, 3)]
        }, ct), ct);
        GetSummary(dirty);
        Assert.Collection(dirty.OfType<TracepointHitEvent>(),
            hit => AssertHit(hit.Hit, breakpoint.Id, script, 3, "main", "7"),
            hit => AssertHit(hit.Hit, nestedBreakpoint.Id, nested, 2, "nested", "99"));
        var restored = GetBreakpoint(breakpoint.Id);
        Assert.Equal(2, restored.Line);
        Assert.True(restored.IsBindingSuppressed);
        Assert.Equal("main", restored.Tracepoint!.Message);

        Assert.True(await session.SetBreakpointEnabledAsync(breakpoint.Id, false, ct));
        Assert.True(await session.SetLineBreakpointTracepointAsync(breakpoint.Id, new("replacement", ["$item"]), ct));
        Assert.False(GetBreakpoint(breakpoint.Id).Enabled);
        var boundRun = RunFile(script) with { LineBreakpointTargets = [new(breakpoint.Id, 2)] };
        var disabled = await ReadToEndAsync(await session.ExecuteAsync(boundRun, ct), ct);
        Assert.Equal(nestedBreakpoint.Id, Assert.Single(disabled.OfType<TracepointHitEvent>()).Hit.BreakpointId);
        Assert.False(GetBreakpoint(breakpoint.Id).IsBindingSuppressed);
        Assert.True(await session.SetBreakpointEnabledAsync(breakpoint.Id, true, ct));
        var rebound = await ReadToEndAsync(await session.ExecuteAsync(boundRun, ct), ct);
        AssertHit(rebound.OfType<TracepointHitEvent>().First().Hit, breakpoint.Id, script, 2, "replacement", "7");
        Assert.True(await session.RemoveBreakpointAsync(breakpoint.Id, ct));
        var removed = await ReadToEndAsync(await session.ExecuteAsync(boundRun, ct), ct);
        Assert.Equal(nestedBreakpoint.Id, Assert.Single(removed.OfType<TracepointHitEvent>()).Hit.BreakpointId);

        BreakpointInfo GetBreakpoint(int id) => Assert.Single(session.GetBreakpointSnapshot(), item => item.Id == id);
    }

    [Fact]
    public async Task KeepsConditionsAndCustomActionsAndCanReplaceAndClearWhilePaused()
    {
        using var files = new ScriptFiles();
        using var timeout = CreateTimeout();
        var ct = timeout.Token;
        await using var session = new PowerShellSession("tracepoint-ownership");
        var script = files.Write("replace.ps1", "'first'\n'second'\n'custom'");
        var pause = await session.AddLineBreakpointAsync(script, 1, ct);
        var target = await session.AddLineBreakpointAsync(script, 2, ct);
        var setup = await session.ExecuteAsync(new ExecutionRequest(
            $"Set-PSBreakpoint -Script {Quote(script)} -Line 3 -Action {{ break }} | Out-Null"), ct);
        GetSummary(await ReadToEndAsync(setup, ct));
        var custom = Assert.Single(session.GetBreakpointSnapshot(), breakpoint => breakpoint.HasCustomAction);
        var tracepoint = new TracepointInfo("original", []);
        Assert.False(await session.SetLineBreakpointTracepointAsync(-1, tracepoint, ct));
        Assert.True(await session.SetLineBreakpointConditionAsync(target.Id, "$true", ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() => session.SetLineBreakpointTracepointAsync(target.Id, tracepoint, ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() => session.SetLineBreakpointTracepointAsync(custom.Id, tracepoint, ct));
        Assert.True(await session.SetLineBreakpointTracepointAsync(target.Id, null, ct));
        Assert.True(await session.SetLineBreakpointTracepointAsync(custom.Id, null, ct));
        Assert.Contains(session.GetBreakpointSnapshot(), item => item.Id == target.Id && item.Condition == "$true");
        Assert.Contains(custom, session.GetBreakpointSnapshot());
        Assert.True(await session.SetLineBreakpointConditionAsync(target.Id, null, ct));
        Assert.True(await session.SetLineBreakpointTracepointAsync(target.Id, tracepoint, ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() => session.SetLineBreakpointConditionAsync(target.Id, "$true", ct));
        Assert.True(await session.SetLineBreakpointConditionAsync(target.Id, null, ct));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            session.SetLineBreakpointTracepointAsync(target.Id, new("bad", ["$item; throw 'bad'"]), ct));
        Assert.Equal("original", Assert.Single(session.GetBreakpointSnapshot(), item => item.Id == target.Id).Tracepoint!.Message);

        var reader = await session.ExecuteAsync(RunFile(script), ct);
        await ExpectStopAsync(reader, pause.Id, ct);
        Assert.True(await session.SetLineBreakpointTracepointAsync(target.Id, new("changed while paused", []), ct));
        var changed = Assert.IsType<BreakpointChangedEvent>(await reader.ReadAsync(ct));
        Assert.Equal("changed while paused", changed.Breakpoint!.Tracepoint!.Message);
        Assert.True(await session.SetLineBreakpointTracepointAsync(target.Id, null, ct));
        changed = Assert.IsType<BreakpointChangedEvent>(await reader.ReadAsync(ct));
        Assert.Equal(target, changed.Breakpoint);
        await session.ResumeDebuggerAsync(DebugResumeActionKind.Continue, ct);
        await ExpectStopAsync(reader, target.Id, ct);
        await session.ResumeDebuggerAsync(DebugResumeActionKind.Continue, ct);
        await ExpectStopAsync(reader, custom.Id, ct);
        await session.ResumeDebuggerAsync(DebugResumeActionKind.Continue, ct);
        GetSummary(await ReadToEndAsync(reader, ct));
    }

    [Fact]
    public async Task CapsHitsAcrossBreakpointsAndResetsTheBudgetForEachExecution()
    {
        using var files = new ScriptFiles();
        using var timeout = CreateTimeout();
        var ct = timeout.Token;
        await using var session = new PowerShellSession("tracepoint-budget");
        var script = files.Write("budget.ps1", """
            param($count)
            foreach ($item in 1..$count) {
                $first = $item
                $second = $item
            }
            'finished'
            """);
        var first = await session.AddLineBreakpointAsync(script, 3, ct);
        var second = await session.AddLineBreakpointAsync(script, 4, ct);
        Assert.True(await session.SetLineBreakpointTracepointAsync(first.Id, new("first", ["item"]), ct));
        Assert.True(await session.SetLineBreakpointTracepointAsync(second.Id, new("second", ["item"]), ct));

        var exact = await RunAsync(500);
        Assert.Equal(1000, exact.OfType<TracepointHitEvent>().Count());
        Assert.Empty(exact.OfType<TracepointLimitReachedEvent>());

        var over = await RunAsync(550);
        var trace = over.Where(item => item is TracepointHitEvent or TracepointLimitReachedEvent).ToArray();
        Assert.Equal(1001, trace.Length);
        Assert.All(trace.Take(1000), item => Assert.IsType<TracepointHitEvent>(item));
        Assert.Equal(1000, Assert.IsType<TracepointLimitReachedEvent>(trace[^1]).Limit);
        Assert.Equal([first.Id, second.Id], trace.OfType<TracepointHitEvent>().Select(item => item.Hit.BreakpointId).Distinct());
        Assert.All(session.GetBreakpointSnapshot(), item => Assert.Equal(1050, item.HitCount));

        var next = await RunAsync(1);
        Assert.Equal([1051, 1051], next.OfType<TracepointHitEvent>().Select(item => item.Hit.HitCount));
        Assert.Empty(next.OfType<TracepointLimitReachedEvent>());

        async Task<List<SessionEvent>> RunAsync(int count)
        {
            var request = RunFile(script) with { ScriptText = $"& {Quote(script)} {count}" };
            var events = await ReadToEndAsync(await session.ExecuteAsync(request, ct), ct);
            Assert.Equal("finished", Assert.Single(GetSummary(events).OutputObjects));
            return events;
        }
    }

    [Fact]
    public async Task ValidatesAndBoundsTracePayloadsWhileKeepingUnusualNamesAndPipelineScope()
    {
        using var files = new ScriptFiles();
        using var timeout = CreateTimeout();
        var ct = timeout.Token;
        await using var session = new PowerShellSession("tracepoint-payload");
        var script = files.Write("payload.ps1", """
            'item' | ForEach-Object {
                ${unusual name} = 'value'
                $long = 'x' * 511 + [char]0xd83d + [char]0xde00 + 'tail'
                $plain = 'y' * 600
                Write-Error 'ignored' -ErrorAction Ignore
                $status = $?
                "status:$status, item:$_, long:$($long.Length), plain:$($plain.Length)"
            }
            """);
        var breakpoint = await session.AddLineBreakpointAsync(script, 6, ct);
        var message = new string('m', 512);
        var names = new[] { "${unusual name}", "long", "plain", "PSItem", "_", "missing", "$?" }
            .Concat(Enumerable.Range(0, 9).Select(index => $"extra{index}")).ToArray();
        var tracepoint = new TracepointInfo(message, names);
        Assert.True(await session.SetLineBreakpointTracepointAsync(breakpoint.Id, tracepoint, ct));
        var messageError = await Assert.ThrowsAsync<ArgumentException>(() =>
            session.SetLineBreakpointTracepointAsync(breakpoint.Id, tracepoint with { Message = message + "m" }, ct));
        Assert.Contains("message cannot exceed 512", messageError.Message);
        var countError = await Assert.ThrowsAsync<ArgumentException>(() =>
            session.SetLineBreakpointTracepointAsync(breakpoint.Id, tracepoint with { Variables = [.. names, "extra"] }, ct));
        Assert.Contains("at most 16 variables", countError.Message);
        var nameError = await Assert.ThrowsAsync<ArgumentException>(() =>
            session.SetLineBreakpointTracepointAsync(breakpoint.Id, tracepoint with { Variables = [new string('v', 129)] }, ct));
        Assert.Contains("128 characters", nameError.Message);

        var events = await ReadToEndAsync(await session.ExecuteAsync(RunFile(script), ct), ct);
        Assert.Equal("status:False, item:item, long:517, plain:600", Assert.Single(GetSummary(events).OutputObjects));
        var hit = Assert.Single(events.OfType<TracepointHitEvent>()).Hit;
        Assert.Equal(message, hit.Message);
        Assert.Equal(names, hit.Values.Select(value => value.Name));
        Assert.Equal(new TracepointValue("${unusual name}", "System.String", "value", true), hit.Values[0]);
        Assert.Equal(new string('x', 511), hit.Values[1].DisplayValue);
        Assert.Equal(new string('y', 512), hit.Values[2].DisplayValue);
        Assert.Equal("item", hit.Values[3].DisplayValue);
        Assert.Equal("item", hit.Values[4].DisplayValue);
        Assert.False(hit.Values[5].IsAvailable);
        Assert.Equal(new TracepointValue("$?", "System.Boolean", "False", true), hit.Values[6]);
    }

    private static void AssertHit(TracepointHit hit, int id, string path, int line, string message, string value)
    {
        Assert.Equal((id, path, line, message), (hit.BreakpointId, hit.Path, hit.Line, hit.Message));
        Assert.Equal(value, Assert.Single(hit.Values).DisplayValue);
    }

    private static ExecutionSummary GetSummary(IEnumerable<SessionEvent> events)
    {
        var summary = Assert.Single(events.OfType<ExecutionCompletedEvent>()).Summary;
        Assert.Empty(summary.Errors);
        Assert.False(summary.WasStopped);
        return summary;
    }

    private static async Task ExpectStopAsync(ChannelReader<SessionEvent> reader, int id, CancellationToken ct)
    {
        await foreach (var item in reader.ReadAllAsync(ct))
        {
            Assert.IsNotType<TracepointHitEvent>(item);
            if (item is DebuggerStoppedEvent stop)
            {
                Assert.Equal(id, Assert.Single(stop.StopInfo.Breakpoints).Id);
                return;
            }
        }
        Assert.Fail($"Expected debugger stop at breakpoint {id}.");
    }

    private static async Task<List<SessionEvent>> ReadToEndAsync(ChannelReader<SessionEvent> reader, CancellationToken ct)
    {
        var events = new List<SessionEvent>();
        await foreach (var item in reader.ReadAllAsync(ct))
        {
            Assert.IsNotType<DebuggerStoppedEvent>(item);
            Assert.IsNotType<ErrorReceivedEvent>(item);
            events.Add(item);
        }
        return events;
    }

    private static CancellationTokenSource CreateTimeout()
    {
        var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        return timeout;
    }

    private static ExecutionRequest RunFile(string path) => new($"& {Quote(path)}", ExecutionKind.File, SourcePath: path);

    private static string Quote(string value) => $"'{value.Replace("'", "''", StringComparison.Ordinal)}'";

    private sealed class ScriptFiles : IDisposable
    {
        private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("psa-tracepoint-");
        public string Root => _directory.FullName;

        public string Write(string filename, string text)
        {
            var path = Path.Combine(Root, filename);
            File.WriteAllText(path, text);
            return path;
        }

        public void Dispose() => _directory.Delete(recursive: true);
    }
}
