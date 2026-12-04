using System.Management.Automation;
using System.Management.Automation.Internal;
using System.Management.Automation.Runspaces;
using System.Threading.Channels;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;
using NativePowerShell = System.Management.Automation.PowerShell;
using static PowerShellAnalyzer.PowerShell.PowerShellSession;

namespace PowerShellAnalyzer.Tests;

public sealed class OwnedDebugInvocationIntegrationTests
{
    [Theory]
    [InlineData(BreakpointKind.Command, null, false, 2, 4, 6)]
    [InlineData(BreakpointKind.Variable, VariableBreakpointAccess.Write, false, 1, 3, 5)]
    [InlineData(BreakpointKind.Variable, VariableBreakpointAccess.Read, false, 2, 4, 6)]
    [InlineData(BreakpointKind.Command, null, true, 4)]
    [InlineData(BreakpointKind.Variable, VariableBreakpointAccess.Write, true, 3)]
    [InlineData(BreakpointKind.Variable, VariableBreakpointAccess.ReadWrite, true, 2)]
    public async Task OwnedNamedBreakpointsUseNativeScopedHitsAndFreshCounts(BreakpointKind kind,
        VariableBreakpointAccess? access, bool withPolicy, params int[] expectedLines)
    {
        using var deadline = Deadline();
        var token = deadline.Token;
        using var other = new Script("${relay reading} = 39\nWrite-Output ${relay reading}");
        using var script = new Script($$"""
            ${relay reading} = 1
            Write-Output ${relay reading}
            ${relay reading} = 2
            Write-Output ${relay reading}
            ${relay reading} = 3
            Write-Output ${relay reading}
            & '{{other.Path.Replace("'", "''")}}'
            $global:privateConditionVisits
            """);
        var target = kind == BreakpointKind.Command ? "Write-Outpu?" : "relay reading";
        var filter = withPolicy ? new BreakpointHitFilter(BreakpointHitMode.Exactly, 2) : null;
        var expectedValue = access == VariableBreakpointAccess.ReadWrite ? 1 : 2;
        var condition = withPolicy
            ? "$($global:privateConditionVisits++; ${relay reading} -eq " + expectedValue + ")"
            : null;
        var spec = new OwnedScriptBreakpoint(0, filter, condition) { Kind = kind, Target = target, Access = access };
        await using var owner = new PowerShellSession("private-named-breakpoints");
        if (kind == BreakpointKind.Variable && withPolicy)
        {
            var debugger = owner.NativeRunspace.Debugger;
            var warmup = debugger.SetVariableBreakpoint("psaWarmDispatch", VariableAccessMode.Write, ScriptBlock.Create("$null = 0"), null);
            try
            {
                var warmed = await FinishAsync(await owner.ExecuteAsync(new("for ($i = 0; $i -lt 2000; $i++) { $psaWarmDispatch = $i }"), token), token);
                Assert.Empty(warmed.Errors);
                Assert.Equal(2000, warmup.HitCount);
            }
            finally { debugger.RemoveBreakpoint(warmup); }
        }
        int? priorId = null;

        for (var launch = 0; launch < 2; launch++)
        {
            Assert.Empty((await FinishAsync(await owner.ExecuteAsync(new("$global:privateConditionVisits = 0"), token), token)).Errors);
            var invocation = Prepare(owner, script, spec);
            var lease = Acquire(owner, invocation);
            var events = await owner.ExecuteOwnedDebugInvocationAsync(invocation, token);
            var entry = await ReadStopAsync(events, token);
            Assert.Empty(entry.Breakpoints);
            var point = Assert.Single(owner.GetBreakpointSnapshot());
            Assert.Equal((kind, target, access, 0), (point.Kind, point.Target, point.Access, point.HitCount));
            Assert.NotEqual(priorId, point.Id);
            priorId = point.Id;
            Assert.True(lease.TryResume(entry.StopId, DebugResumeActionKind.Continue));

            for (var index = 0; index < expectedLines.Length; index++)
            {
                var hit = await ReadOwnedNamedStopAsync(events, token);
                Assert.True(hit.WasOwnedScriptBreakpoint);
                Assert.Equal((script.Path, expectedLines[index]), (hit.ScriptPath, hit.Line));
                Assert.Equal(point with { HitCount = withPolicy ? 2 : index + 1 }, Assert.Single(hit.Breakpoints));
                Assert.True(lease.TryResume(hit.StopId, DebugResumeActionKind.Continue));
            }

            var summary = await FinishAsync(events, token);
            Assert.Empty(summary.Errors);
            Assert.Equal(new object[] { 1, 2, 3, 39, withPolicy ? 1 : 0 }, summary.OutputObjects);
            Assert.Empty(owner.GetBreakpointSnapshot());
        }
    }

    private static async Task<DebugStopInfo> ReadOwnedNamedStopAsync(ChannelReader<SessionEvent> events, CancellationToken token)
    {
        await foreach (var item in events.ReadAllAsync(token))
        {
            if (item is DebuggerStoppedEvent stop) return stop.StopInfo;
            if (item is ExecutionCompletedEvent completed)
                Assert.Fail($"Expected named breakpoint stop. Errors: {string.Join(" | ", completed.Summary.Errors)}. " +
                    $"Outputs: {string.Join(" | ", completed.Summary.OutputObjects)}.");
        }
        throw new InvalidOperationException("The invocation ended without a named breakpoint stop.");
    }

    [Theory]
    [InlineData(BreakpointKind.Command, null)]
    [InlineData(BreakpointKind.Variable, VariableBreakpointAccess.Write)]
    public async Task OwnedNamedConditionCannotRunAgainstReplacementSourceAtTheSamePath(
        BreakpointKind kind, VariableBreakpointAccess? access)
    {
        using var deadline = Deadline();
        var token = deadline.Token;
        using var script = new Script("'outer entry'\n& $PSCommandPath\n'unreached tail'\n");
        const string replacement = "$reading = 41\nWrite-Output 'unreviewed command'\n";
        await using var owner = new PowerShellSession("private-named-replacement-source");
        owner.NativeRunspace.SessionStateProxy.SetVariable("unexpectedNamedCondition", 0);
        var definition = new OwnedScriptBreakpoint(0, Condition: "$($global:unexpectedNamedCondition++; $true)")
        {
            Kind = kind, Target = kind == BreakpointKind.Command ? "Write-Output" : "reading", Access = access
        };
        var invocation = Prepare(owner, script, definition);
        var lease = Acquire(owner, invocation);
        var events = await owner.ExecuteOwnedDebugInvocationAsync(invocation, token);
        var stop = await ReadStopAsync(events, token);
        await File.WriteAllTextAsync(script.Path, replacement, token);
        Assert.True(lease.TryResume(stop.StopId, DebugResumeActionKind.Continue));
        var summary = await FinishAsync(events, token);
        Assert.Contains(summary.Errors, error => error.Contains("could not verify the saved-source breakpoint", StringComparison.Ordinal));
        Assert.Equal("outer entry", Assert.Single(summary.OutputObjects));
        Assert.Equal(0, owner.NativeRunspace.SessionStateProxy.GetVariable("unexpectedNamedCondition"));
        Assert.Empty(owner.GetBreakpointSnapshot());
    }

    [Theory]
    [InlineData("$relay.Banks[0] = [ordered]@{ 'east/relay' = $savedStation }")]
    [InlineData("$relay.Banks[0]['east/relay'] = [pscustomobject]@{ Reading = 42 }")]
    [InlineData("$savedStation.PSObject.Properties.Remove('Reading'); $savedStation | Add-Member NoteProperty Reading 42")]
    public async Task OwnedNestedLocalNoteEditsOnlyTheCapturedStoredProperty(string replaceStorage)
    {
        using var deadline = Deadline();
        var token = deadline.Token;
        using var script = new Script("""
            function Read-Station {
                $savedStation = [pscustomobject]@{ Reading = 41 }
                $savedStation | Add-Member ScriptProperty Probe { $script:reads++; throw 'Unexpected getter' }
                $relay = [pscustomobject]@{ Label = 'Station east'; Banks = @([ordered]@{ 'east/relay' = $savedStation }) }
                $sameRelay = $relay
                Set-Variable -Name lockedRelay -Option ReadOnly -Value $relay
                $relay.Banks[0]['east/relay'].Reading
                $savedStation.Reading
            }
            $script:reads = 0
            $relay = [pscustomobject]@{ Label = 'Caller' }
            Read-Station
            $script:reads
            """);
        await using var session = new PowerShellSession("owned-note-edit");
        var invocation = Prepare(session, script, new(7));
        var lease = Acquire(session, invocation);
        var events = await session.ExecuteOwnedDebugInvocationAsync(invocation, token);
        var entry = await ReadStopAsync(events, token);
        Assert.True(lease.TryResume(entry.StopId, DebugResumeActionKind.Continue));
        var stop = await ReadStopAsync(events, token);
        Assert.Equal(7, stop.Line);
        const string suffix = ".Banks[0]['east/relay'].Reading";
        var row = Local(stop, "relay");
        var member = Find(row, suffix);
        Assert.True(member.CanSetValue);
        Assert.Null(row.RawValue);
        Assert.False(Find(row, ".Banks[0]['east/relay']").CanSetValue);
        var caller = Assert.Single(stop.CallStack, frame => frame.Line == 12);
        var callerRelay = Assert.Single(caller.Locals, local => local.Name == "relay");
        Assert.False(Find(callerRelay, ".Label").CanSetValue);
        Assert.False(Find(Local(stop, "lockedRelay"), suffix).CanSetValue);
        var probe = Assert.Single(Find(row, ".Banks[0]['east/relay']").Children, child => child.Name == "Probe");
        Assert.Equal("Not read", probe.Value);
        Assert.False(probe.CanSetValue);
        Assert.Null(await Open(row, member, caller.Index));
        Assert.Null(await Open(row with { }, member));
        Assert.Null(await Open(row, member with { }));
        Assert.Null(await Open(Local(stop, "sameRelay"), member));
        Assert.Null(await Open(row, probe));

        var draft = Assert.IsType<InspectorNestedNoteDraft>(await Open(row, member));
        Assert.Equal(("$relay" + suffix, "Int32", "41", true), (draft.Path, draft.TypeName, draft.Text, draft.IsPausedLocal));
        Assert.False((await Apply(draft with { }, "42")).WasApplied);
        Assert.Contains("Int32", (await Apply(draft, "6 * 7")).Error);
        Assert.Equal("41", await Watch());
        var result = await Apply(draft, "42");
        Assert.True(result.WasApplied, result.Error);
        var refreshed = Assert.IsType<DebugStopInfo>(result.RefreshedStop);
        Assert.Equal(stop.StopId, refreshed.StopId);
        Assert.Equal("41", member.Value);
        Assert.Equal("42", Find(Local(refreshed, "relay"), suffix).Value);
        Assert.Equal("42", await Watch());
        Assert.Null(await Open(row, member));

        var live = Local(refreshed, "relay");
        var refreshedMember = Find(live, suffix);
        var stale = Assert.IsType<InspectorNestedNoteDraft>(await Open(live, refreshedMember));
        var label = Find(live, ".Label");
        var canceled = Assert.IsType<InspectorNestedNoteDraft>(await Open(live, label));
        session.DiscardOwnedLocalNote(lease, canceled);
        Assert.False((await Apply(canceled, "changed")).WasApplied);
        var resumeDraft = Assert.IsType<InspectorNestedNoteDraft>(await Open(live, label));
        var request = new DebuggerConsoleRequest(Guid.NewGuid(), stop.StopId, 0, replaceStorage);
        Assert.True(await lease.TryEvaluateConsoleAsync(request, token));
        Assert.Equal(OwnedDebuggerConsoleEventKind.Completed, (await ReadImmediateAsync(events, request, token))[^1].Kind);
        Assert.Equal("42", await Watch());
        Assert.Contains("changed", (await Apply(stale, "43")).Error);
        Assert.Null(await Open(live, refreshedMember));
        Assert.True(lease.TryResume(stop.StopId, DebugResumeActionKind.StepOver));
        var next = await ReadStopAsync(events, token);
        Assert.NotEqual(stop.StopId, next.StopId);
        Assert.False((await Apply(resumeDraft, "changed")).WasApplied);
        Assert.True(lease.TryResume(next.StopId, DebugResumeActionKind.Continue));
        var completed = await FinishAsync(events, token);
        Assert.Empty(completed.Errors);
        Assert.Equal(new object[] { 42, 42, 0 }, completed.OutputObjects);

        static DebugVariableInfo Local(DebugStopInfo capture, string name) => Assert.Single(capture.Locals, local => local.Name == name);
        static DebugCapturedLocalMember Find(DebugVariableInfo local, string path) =>
            Assert.Single(Flatten(Assert.IsType<DebugCapturedLocalStructure>(local.CapturedStructure).Members), node => node.WatchSuffix == path);
        static IEnumerable<DebugCapturedLocalMember> Flatten(IReadOnlyList<DebugCapturedLocalMember> nodes) =>
            nodes.SelectMany(node => Flatten(node.Children).Prepend(node));
        Task<InspectorNestedNoteDraft?> Open(DebugVariableInfo local, DebugCapturedLocalMember node, int frame = 0) =>
            session.OpenOwnedLocalNoteAsync(lease, stop.StopId, frame, local, node, token);
        Task<DebuggerLocalEditResult> Apply(InspectorNestedNoteDraft edit, string value) =>
            session.ApplyOwnedLocalNoteAsync(lease, edit, value, token);
        async Task<string?> Watch() => (await lease.TryReadWatchAsync(stop.StopId, 0, "$sameRelay" + suffix,
            DebuggerWatchEvaluationMode.Automatic, token, default))?.Text;
    }

    [Fact]
    public async Task CallerImmediateCompletesTheSelectedFramesCommandsAndExactParameterSpans()
    {
        using var deadline = Deadline();
        var token = deadline.Token;
        using var script = new Script(CallerCommandCompletionTests.Source);
        await using var session = new PowerShellSession("owned-caller-commands");
        var invocation = Prepare(session, script, new(CallerCommandCompletionTests.StopLine));
        var lease = Acquire(session, invocation);
        var events = await session.ExecuteOwnedDebugInvocationAsync(invocation, token);
        var entry = await ReadStopAsync(events, token);
        Assert.True(lease.TryResume(entry.StopId, DebugResumeActionKind.Continue));
        var stop = await ReadStopAsync(events, token);
        var caller = Assert.Single(stop.CallStack, frame => frame.FunctionName == "Invoke-PsaCaller");
        Assert.True(caller.HasVerifiedLocalScope);
        await CallerCommandCompletionTests.CheckItems((text, caret) => lease.CompleteConsoleAsync(stop.StopId, caller.Index, text, caret, token));
        var signature = await lease.GetConsoleSignatureAsync(stop.StopId, caller.Index, "ReadProbe -Sta", 14, token);
        CallerCommandCompletionTests.CheckSignature(signature);
        var request = new DebuggerConsoleRequest(Guid.NewGuid(), stop.StopId, caller.Index, "ReadProbe -StationId Coast");
        Assert.True(await lease.TryEvaluateConsoleAsync(request, token));
        var immediate = await ReadImmediateAsync(events, request, token);
        Assert.Contains(immediate, item => item.Text == "caller:Coast\n");
        Assert.True(lease.TryResume(stop.StopId, DebugResumeActionKind.StepOver));
        var next = await ReadStopAsync(events, token);
        Assert.Empty(await lease.CompleteConsoleAsync(stop.StopId, caller.Index, "Get-Call", 8, token));
        Assert.True(lease.TryResume(next.StopId, DebugResumeActionKind.Continue));
        var completed = await FinishAsync(events, token);
        Assert.Empty(completed.Errors);
        Assert.Equal(new object[] { "stop", "callee:42" }, completed.OutputObjects);
    }

    [Fact]
    public async Task OwnedCollectionDraftsReplaceOnlyTheVerifiedSlotAndRetireOnRefreshDriftAndResume()
    {
        using var deadline = Deadline();
        var token = deadline.Token;
        var text = await File.ReadAllTextAsync(DebuggerLocalCollectionIntegrationTests.ScriptPath, token);
        using var script = new Script(text);
        await using var session = new PowerShellSession("owned-collection-edit");
        var invocation = Prepare(session, script, new(DebuggerLocalCollectionIntegrationTests.StopLine));
        var lease = Acquire(session, invocation);
        var events = await session.ExecuteOwnedDebugInvocationAsync(invocation, token);
        var entry = await ReadStopAsync(events, token);
        Assert.True(lease.TryResume(entry.StopId, DebugResumeActionKind.Continue));
        var stop = await ReadStopAsync(events, token);
        var samples = Local(stop, "samples");
        var caller = Assert.Single(stop.CallStack, frame => frame.FunctionName == "Invoke-CollectionCaller");
        Assert.True(samples.CanEditCollection);
        Assert.False(samples.CanSetValue);
        Assert.Null(samples.RawValue);
        foreach (var name in new[] { "validated", "frozen", "tooLarge", "nested" }) Assert.False(Local(stop, name).CanEditCollection, name);
        Assert.False(Assert.Single(caller.Locals, row => row.Name == "settings").CanEditCollection);
        Assert.Null(await session.OpenOwnedLocalCollectionAsync(lease, stop.StopId, caller.Index, samples, token));
        Assert.Null(await session.OpenOwnedLocalCollectionAsync(lease, stop.StopId, 0, samples with { }, token));

        var array = await Open(stop, "samples");
        var stagedMap = await Open(stop, "settings");
        Assert.Equal(["12", "17", "21"], array.Items);
        Assert.False((await Apply(array with { }, new(["9"]))).WasApplied);
        Assert.Contains("Int32", (await Apply(array, new(["6 * 7"]))).Error);
        var before = await Watch("$samples[0]");
        Assert.Equal("12", before);

        var refreshed = AssertRefresh(await Apply(array, new(["42", "21", "12", "8"])), "samples");
        Assert.Equal("42", await Watch("$samples[0]"));
        Assert.Equal("12", await Watch("$arrayAlias[0]"));
        Assert.False((await Apply(stagedMap, new([], []))).WasApplied);

        var map = await Open(refreshed, "settings");
        Assert.Equal(["Mode", "Level"], map.Keys);
        var mapItems = new InspectorCollectionEditSubmission([], [new("Mode", "ready", 0), new("Level", "8", 1), new("Enabled", "true", null, "Boolean")]);
        var discarded = await Open(refreshed, "settings");
        session.DiscardOwnedLocalCollection(lease, discarded);
        Assert.False((await Apply(discarded, mapItems)).WasApplied);
        refreshed = AssertRefresh(await Apply(map, mapItems), "settings");
        Assert.Equal("ready", await Watch("$settings['Mode']"));
        Assert.Equal("draft", await Watch("$mapAlias['Mode']"));

        var queue = await Open(refreshed, "queue");
        Assert.Equal(["String", "Int32", "Boolean"], queue.ItemTypes!.Select(type => type.Name));
        refreshed = AssertRefresh(await Apply(queue, new([], MixedArrayEntries:
            [new("false", 2), new("ready", 0), new("31", 1)])), "queue");
        Assert.Equal("False", await Watch("$queue[0]"));
        Assert.Equal("review", await Watch("$queueAlias[0]"));

        var drifted = await Open(refreshed, "samples");
        var request = new DebuggerConsoleRequest(Guid.NewGuid(), stop.StopId, stop.ActiveFrameIndex, "$samples[0] = 53");
        Assert.True(await lease.TryEvaluateConsoleAsync(request, token));
        Assert.Equal(OwnedDebuggerConsoleEventKind.Completed, (await ReadImmediateAsync(events, request, token))[^1].Kind);
        Assert.Equal("53", await Watch("$samples[0]"));
        Assert.Contains("changed after this capture", (await Apply(drifted, new(["9"]))).Error);
        Assert.Null(await session.OpenOwnedLocalCollectionAsync(lease, stop.StopId, 0, Local(refreshed, "samples"), token));

        var draftAtResume = await Open(refreshed, "settings");
        Assert.True(lease.TryResume(stop.StopId, DebugResumeActionKind.StepOver));
        var next = await ReadStopAsync(events, token);
        Assert.NotEqual(stop.StopId, next.StopId);
        Assert.False((await Apply(draftAtResume, mapItems)).WasApplied);
        Assert.True(lease.TryResume(next.StopId, DebugResumeActionKind.Continue));
        var complete = await FinishAsync(events, token);
        Assert.Empty(complete.Errors);
        Assert.Equal(new object[] { "Int32[]:53,21,12,8", "Int32[]:12,17,21", "OrderedDictionary:Mode,Level,Enabled:ready,8,True",
            "OrderedDictionary:Mode,Level:draft,3", "Object[]:False,ready,31", "Object[]:review,7,True", "caller" }, complete.OutputObjects);

        static DebugVariableInfo Local(DebugStopInfo capture, string name) => Assert.Single(capture.Locals, row => row.Name == name);
        async Task<InspectorCollectionEditDraft> Open(DebugStopInfo capture, string name) => Assert.IsType<InspectorCollectionEditDraft>(
            await session.OpenOwnedLocalCollectionAsync(lease, capture.StopId, capture.ActiveFrameIndex, Local(capture, name), token));
        Task<DebuggerLocalEditResult> Apply(InspectorCollectionEditDraft draft, InspectorCollectionEditSubmission submission) =>
            session.ApplyOwnedLocalCollectionAsync(lease, draft, submission, token);
        async Task<string?> Watch(string expression) => (await lease.TryReadWatchAsync(stop.StopId, 0, expression,
            DebuggerWatchEvaluationMode.Automatic, token, default))?.Text;
        DebugStopInfo AssertRefresh(DebuggerLocalEditResult result, string local)
        {
            Assert.True(result.WasApplied, result.Error);
            var snapshot = Assert.IsType<DebugStopInfo>(result.RefreshedStop);
            Assert.Equal((stop.StopId, stop.Line, stop.Column), (snapshot.StopId, snapshot.Line, snapshot.Column));
            Assert.Null(Local(snapshot, local).RawValue);
            Assert.True(Local(snapshot, local).CanEditCollection);
            return snapshot;
        }
    }

    [Fact]
    public async Task OwnedScalarEditChecksExactStopRowAndStoredValueAndRefreshesOnlyDetachedLocals()
    {
        using var deadline = Deadline();
        var token = deadline.Token;
        using var script = new Script("""
            function Read-Station {
                $reading = 41
                [int] $typed = 7
                $samples = @(1, 2, 3)
                "$reading/$typed"
            }
            $reading = 90
            Read-Station
            $reading
            """);
        await using var session = new PowerShellSession("owned-local-edit");
        var invocation = Prepare(session, script, new(5));
        var lease = Acquire(session, invocation);
        var events = await session.ExecuteOwnedDebugInvocationAsync(invocation, token);
        var entry = await ReadStopAsync(events, token);
        Assert.True(lease.TryResume(entry.StopId, DebugResumeActionKind.Continue));
        var stopped = await ReadStopAsync(events, token);
        var reading = Assert.Single(stopped.Locals, row => row.Name == "reading");
        var typed = Assert.Single(stopped.Locals, row => row.Name == "typed");
        var samples = Assert.Single(stopped.Locals, row => row.Name == "samples");
        var caller = Assert.Single(stopped.CallStack, frame => frame.Index != stopped.ActiveFrameIndex && frame.ScriptPath == script.Path);
        var callerReading = Assert.Single(caller.Locals, row => row.Name == "reading");
        Assert.True(reading.CanSetValue);
        Assert.False(typed.CanSetValue);
        Assert.False(samples.CanSetValue);
        Assert.Null(samples.RawValue);
        Assert.False(callerReading.CanSetValue);
        Assert.False((await Set(entry.StopId, 0, reading, "42")).WasApplied);
        Assert.False((await Set(stopped.StopId, caller.Index, callerReading, "42")).WasApplied);
        Assert.False((await Set(stopped.StopId, 0, reading with { }, "42")).WasApplied);
        var invalid = await Set(stopped.StopId, 0, reading, "41 + 1");
        Assert.False(invalid.WasApplied);
        Assert.Contains("Int32 literal", invalid.Error);
        Assert.Equal("41", (await Watch())?.Text);

        var applied = await Set(stopped.StopId, 0, reading, "42");
        Assert.True(applied.WasApplied, applied.Error);
        var refresh = Assert.IsType<DebugStopInfo>(applied.RefreshedStop);
        Assert.Equal((stopped.StopId, stopped.ScriptPath, stopped.Line, stopped.Column, true),
            (refresh.StopId, refresh.ScriptPath, refresh.Line, refresh.Column, refresh.WasOwnedScriptBreakpoint));
        Assert.Null(Assert.Single(refresh.Locals, row => row.Name == "samples").RawValue);
        Assert.Equal("42", Assert.Single(refresh.Locals, row => row.Name == "reading").DisplayValue);
        Assert.Equal("42", (await Watch())?.Text);
        Assert.False((await Set(stopped.StopId, 0, reading, "43")).WasApplied);
        Assert.True(lease.TryResume(stopped.StopId, DebugResumeActionKind.StepOut));
        var callerStop = await ReadStopAsync(events, token);
        var refreshedReading = Assert.Single(refresh.Locals, row => row.Name == "reading");
        Assert.False((await Set(callerStop.StopId, 0, refreshedReading, "43")).WasApplied);
        Assert.False((await Set(stopped.StopId, 0, refreshedReading, "43")).WasApplied);
        Assert.True(lease.TryResume(callerStop.StopId, DebugResumeActionKind.Continue));
        var completed = await FinishAsync(events, token);
        Assert.Empty(completed.Errors);
        Assert.Equal(new object[] { "42/7", 90 }, completed.OutputObjects);

        Task<DebuggerLocalEditResult> Set(long stopId, int frameIndex, DebugVariableInfo local, string text) =>
            session.SetOwnedLocalValueAsync(lease, stopId, frameIndex, local, text, token);

        Task<OwnedDebuggerWatchValue?> Watch() =>
            lease.TryReadWatchAsync(stopped.StopId, 0, "$reading", DebuggerWatchEvaluationMode.Automatic, token, default);
    }

    [Fact]
    public async Task OwnedScalarEditRejectsAValueChangedByImmediateSinceCapture()
    {
        using var deadline = Deadline();
        var token = deadline.Token;
        using var script = new Script("$reading = 41\n$reading\n");
        await using var session = new PowerShellSession("owned-local-edit-drift");
        var invocation = Prepare(session, script, new(2));
        var lease = Acquire(session, invocation);
        var events = await session.ExecuteOwnedDebugInvocationAsync(invocation, token);
        var entry = await ReadStopAsync(events, token);
        Assert.True(lease.TryResume(entry.StopId, DebugResumeActionKind.Continue));
        var stop = await ReadStopAsync(events, token);
        var row = Assert.Single(stop.Locals, local => local.Name == "reading");
        Assert.True(row.CanSetValue);
        var request = new DebuggerConsoleRequest(Guid.NewGuid(), stop.StopId, stop.ActiveFrameIndex,
            "Microsoft.PowerShell.Utility\\Set-Variable -Name reading -Value 53 -Scope 2");
        Assert.True(await lease.TryEvaluateConsoleAsync(request, token));
        Assert.Equal(OwnedDebuggerConsoleEventKind.Completed, (await ReadImmediateAsync(events, request, token))[^1].Kind);
        var current = await lease.TryReadWatchAsync(stop.StopId, stop.ActiveFrameIndex, "$reading",
            DebuggerWatchEvaluationMode.Automatic, token, default);
        Assert.Equal("53", current?.Text);
        var stale = await session.SetOwnedLocalValueAsync(lease, stop.StopId, stop.ActiveFrameIndex, row, "42", token);
        Assert.False(stale.WasApplied);
        Assert.Contains("changed after this capture", stale.Error);
        Assert.True(lease.TryResume(stop.StopId, DebugResumeActionKind.Continue));
        Assert.Equal(53, Assert.Single((await FinishAsync(events, token)).OutputObjects));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OwnedRunToCursorTargetsCapturedCallerAndRetiresAtAnEarlierStop(bool interrupt)
    {
        using var deadline = Deadline();
        var token = deadline.Token;
        using var script = new Script("& \"$PSScriptRoot/child.ps1\"\n$reading = 1\n$reading += 20\n$reading\n");
        var child = Path.Combine(Path.GetDirectoryName(script.Path)!, "child.ps1");
        await File.WriteAllTextAsync(child, "'child before'\n'child after'\n", token);
        await using var session = new PowerShellSession("owned-run-to-caller");
        var invocation = interrupt ? Prepare(session, script, new(2)) : Prepare(session, script);
        var lease = Acquire(session, invocation);
        var events = await session.ExecuteOwnedDebugInvocationAsync(invocation, token);
        var entry = await ReadStopAsync(events, token);
        Assert.True(lease.TryResume(entry.StopId, DebugResumeActionKind.StepInto));
        var paused = await ReadStopAsync(events, token);
        Assert.Equal(child, paused.ScriptPath);
        var caller = Assert.Single(paused.CallStack, frame => frame.ScriptPath == script.Path && !frame.IsHostInfrastructure);
        Assert.Equal(script.Text, session.ReadOwnedCapturedSource(lease, paused.StopId, caller.Index, token)?.Text);
        Assert.Equal("'child before'\n'child after'\n",
            session.ReadOwnedCapturedSource(lease, paused.StopId, paused.ActiveFrameIndex, token)?.Text);
        Assert.Null(session.ReadOwnedCapturedSource(lease, entry.StopId, caller.Index, token));
        Assert.Null(session.ReadOwnedCapturedSource(lease, paused.StopId, 999, token));
        var target = new RunToCursorPosition(3, 2);
        Assert.Equal(RunToCursorResult.StopChanged, await session.RunToOwnedCursorAsync(lease, entry.StopId, caller.Index, target, token));
        Assert.Equal(RunToCursorResult.SourceChanged, await session.RunToOwnedCursorAsync(lease, paused.StopId, 999, target, token));
        Assert.Equal(RunToCursorResult.NotExecutable, await session.RunToOwnedCursorAsync(lease, paused.StopId,
            paused.ActiveFrameIndex, new(paused.Line, paused.Column), token));
        Assert.Equal(RunToCursorResult.StopChanged, await session.RunToCursorAsync(new(paused.StopId, script.Path, script.Text, 3), token));
        Assert.Equal(RunToCursorResult.Started, await session.RunToOwnedCursorAsync(lease, paused.StopId, caller.Index, target, token));

        var landed = await ReadStopAsync(events, token);
        Assert.Null(session.ReadOwnedCapturedSource(lease, paused.StopId, caller.Index, token));
        Assert.Equal((script.Path, interrupt ? 2 : 3, 1), (landed.ScriptPath, landed.Line, landed.Column));
        Assert.Equal(!interrupt, landed.WasRunToCursor);
        Assert.Equal(interrupt, landed.WasOwnedScriptBreakpoint);
        Assert.Equal(interrupt ? 1 : 0, landed.Breakpoints.Count);
        Assert.True(lease.TryResume(landed.StopId, DebugResumeActionKind.Continue));
        var completed = await FinishAsync(events, token);
        Assert.Empty(completed.Errors);
        Assert.Equal(new object[] { "child before", "child after", 21 }, completed.OutputObjects);
        Assert.Empty(session.GetBreakpointSnapshot());
    }

    [Fact]
    public async Task OwnedRunToCursorDoesNotStopOnReplacementSourceAtTheSamePath()
    {
        using var deadline = Deadline();
        var token = deadline.Token;
        using var script = new Script("& \"$PSScriptRoot/child.ps1\"\n'root completed'\n");
        var child = Path.Combine(Path.GetDirectoryName(script.Path)!, "child.ps1");
        await File.WriteAllTextAsync(child, """
            [IO.File]::WriteAllText($PSCommandPath, "'replacement first'`n'replacement second'`n'replacement at target'")
            & $PSCommandPath; return
            'original target was not taken'
            """, token);
        await using var session = new PowerShellSession("owned-run-to-replaced-child");
        var invocation = Prepare(session, script);
        var lease = Acquire(session, invocation);
        var events = await session.ExecuteOwnedDebugInvocationAsync(invocation, token);
        var entry = await ReadStopAsync(events, token);
        Assert.True(lease.TryResume(entry.StopId, DebugResumeActionKind.StepInto));
        var paused = await ReadStopAsync(events, token);
        Assert.Equal(child, paused.ScriptPath);
        Assert.Equal(RunToCursorResult.Started, await session.RunToOwnedCursorAsync(lease, paused.StopId,
            paused.ActiveFrameIndex, new(3, 1), token));

        var completed = await FinishAsync(events, token);
        Assert.Empty(completed.Errors);
        Assert.Equal(new object[] { "replacement first", "replacement second", "replacement at target", "root completed" }, completed.OutputObjects);
        Assert.Empty(session.GetBreakpointSnapshot());
    }

    [Fact]
    public async Task OwnedImmediateSignaturesUseLoadedCommandsAndExactStoredCallerReceivers()
    {
        using var deadline = Deadline();
        var token = deadline.Token;
        using var script = new Script("""
            function Invoke-PsaReading {
                param([string] $Station)
                $value = 42
                $stationData = [pscustomobject]@{ Metadata = @{ Names = @(42) } }
                $value
            }
            Set-Alias psaReading Invoke-PsaReading
            $value = 'Harbor'
            $stationData = [pscustomobject]@{ Metadata = @{ Names = @('Harbor') } }
            Invoke-PsaReading
            """);
        await using var session = new PowerShellSession("owned-immediate-signature");
        var invocation = Prepare(session, script, new(5));
        var lease = Acquire(session, invocation);
        var events = await session.ExecuteOwnedDebugInvocationAsync(invocation, token);
        var entry = await ReadStopAsync(events, token);
        Assert.True(lease.TryResume(entry.StopId, DebugResumeActionKind.Continue));
        var stop = await ReadStopAsync(events, token);
        var active = stop.ActiveFrameIndex;
        var caller = Assert.Single(stop.CallStack, frame => frame.ScriptPath == script.Path && frame.Index != active).Index;

        var command = Assert.IsType<CommandSignatureHelp>(await Query(active, "psaReading -Sta"));
        Assert.Equal("Invoke-PsaReading", command.CommandName);
        Assert.Equal("psaReading", command.InvocationName);
        Assert.Equal(CommandSignatureSource.DebuggerFrame, command.Source);
        Assert.Contains(command.Signatures, set => set.ActiveParameter == "Station");
        var callerCommand = Assert.IsType<CommandSignatureHelp>(await Query(caller, "psaReading -Sta"));
        Assert.Equal(CommandSignatureSource.DebuggerCaller, callerCommand.Source);
        Assert.Contains(callerCommand.Signatures, set => set.ActiveParameter == "Station");
        Assert.Null(await Query(active, "$value.Substring("));
        var method = Assert.IsType<CommandSignatureHelp>(await Query(caller, "$value.Substring("));
        Assert.Equal(CommandSignatureSource.DebuggerCaller, method.Source);
        Assert.True(method.IsDotNetMethod);
        Assert.Equal("string", method.ModuleName);
        Assert.Contains(method.Signatures, set => set.Syntax.Contains("startIndex", StringComparison.Ordinal));
        const string nested = "$stationData.Metadata['Names'][0].Substring(";
        Assert.Null(await Query(active, nested));
        var nestedCaller = Assert.IsType<CommandSignatureHelp>(await Query(caller, nested));
        Assert.Equal(CommandSignatureSource.DebuggerCaller, nestedCaller.Source);
        Assert.Equal("string", nestedCaller.ModuleName);
        Assert.Null(await Query(caller, "$global:value.Substring("));
        Assert.Null(await Query(active, "using module './missing.psm1'\npsaReading -Sta"));
        Assert.Null(await lease.GetConsoleSignatureAsync(entry.StopId, active, "psaReading -Sta", 15, token));
        Assert.Null(await Query(975, "psaReading -Sta"));
        Assert.False(events.TryPeek(out _));
        Assert.True(lease.TryResume(stop.StopId, DebugResumeActionKind.Continue));
        Assert.Equal(42, Assert.Single((await FinishAsync(events, token)).OutputObjects));

        Task<CommandSignatureHelp?> Query(int frame, string text) =>
            lease.GetConsoleSignatureAsync(stop.StopId, frame, text, text.Length, token);
    }

    [Fact]
    public async Task OwnedImmediateCompletionUsesNativeActiveAndIsolatedStoredCallerScope()
    {
        using var deadline = Deadline();
        var token = deadline.Token;
        using var script = new Script("""
            function Get-Reading {
                $label = 'active'
                $item = [pscustomobject]@{ ActiveName = 'active' }
                $map = @{ ActiveKey = 1 }
                $reading = 20
                $reading
            }
            Set-Alias psaOwnedLookup Get-Item
            $item = [pscustomobject]@{ CallerName = 'caller' }
            $map = @{ CallerKey = 2 }
            $callerOnly = 'caller'
            Get-Reading
            """);
        await using var session = new PowerShellSession("owned-immediate-completion");
        var invocation = Prepare(session, script, new(6));
        var lease = Acquire(session, invocation);
        var events = await session.ExecuteOwnedDebugInvocationAsync(invocation, token);
        var entry = await ReadStopAsync(events, token);
        Assert.True(lease.TryResume(entry.StopId, DebugResumeActionKind.Continue));
        var stop = await ReadStopAsync(events, token);
        var active = stop.ActiveFrameIndex;
        var caller = Assert.Single(stop.CallStack, frame => frame.ScriptPath == script.Path && frame.Index != active).Index;

        await CheckAsync(active, "Get-I| # keep", "Get-Item", CompletionKind.Command, 0, 5);
        await CheckAsync(active, "psaOwnedLook|", "psaOwnedLookup", CompletionKind.Command, 0, 12);
        await CheckAsync(active, "Get-Item -Lit|", "-LiteralPath", CompletionKind.ParameterName, 9, 4);
        await CheckAsync(active, "$read| # keep", "$reading", CompletionKind.Variable, 0, 5);
        await CheckAsync(active, "$item.Act|", "ActiveName", CompletionKind.Property, 6, 3);
        await CheckAsync(active, "$label.Subst|", "Substring(", CompletionKind.Method, 7, 5);
        await CheckAsync(active, "[string]::IsNullOrWhi|", "IsNullOrWhiteSpace(", CompletionKind.Method, 10, 11);
        await CheckAsync(caller, "$call| # keep", "$callerOnly", CompletionKind.Variable, 0, 5);
        await CheckAsync(caller, "$item.Call| # keep", "CallerName", CompletionKind.Property, 6, 4);
        await CheckAsync(caller, "$item.| # keep", "CallerName", CompletionKind.Property, 6, 0);
        await CheckAsync(caller, "$map['Ca|'] # keep", "'CallerKey'", CompletionKind.Property, 5, 4);
        await CheckAsync(active, "Get-Item @| # keep", "@reading", CompletionKind.Variable, 9, 1);
        await CheckAsync(caller, "Get-Item @| # keep", "@callerOnly", CompletionKind.Variable, 9, 1);
        await CheckAsync(caller, "Get-Item @cal|lerOnly # keep", "@callerOnly", CompletionKind.Variable, 9, 11);
        Assert.DoesNotContain(await lease.CompleteConsoleAsync(stop.StopId, caller, "Get-Item @", 10, token),
            item => item.CompletionText == "@reading");
        Assert.Empty(await lease.CompleteConsoleAsync(stop.StopId, caller, "Get-Item @global:cal", 20, token));
        Assert.Empty(await lease.CompleteConsoleAsync(stop.StopId, caller, "$read", 5, token));
        Assert.Empty(await lease.CompleteConsoleAsync(entry.StopId, active, "$read", 5, token));
        Assert.Empty(await lease.CompleteConsoleAsync(stop.StopId, 975, "$read", 5, token));
        Assert.False(events.TryPeek(out _));
        Assert.True(lease.TryResume(stop.StopId, DebugResumeActionKind.Continue));
        var result = await FinishAsync(events, token);
        Assert.Equal(20, Assert.Single(result.OutputObjects));

        async Task CheckAsync(int frame, string marked, string text, CompletionKind kind, int start, int length)
        {
            var caret = marked.IndexOf('|');
            var rows = await lease.CompleteConsoleAsync(stop.StopId, frame, marked.Remove(caret, 1), caret, token);
            var row = Assert.Single(rows, item => item.CompletionText == text);
            Assert.Equal((kind, start, length), (row.Kind, row.ReplacementIndex, row.ReplacementLength));
        }
    }

    [Fact]
    public async Task OwnedImmediateCompletionCancellationDoesNotReleaseRunningCompleterOrPublishItsOutput()
    {
        using var deadline = Deadline();
        var token = deadline.Token;
        using var completionToken = CancellationTokenSource.CreateLinkedTokenSource(token);
        using var gate = new DebuggerPauseTestGate();
        using var script = new Script($$"""
            function Invoke-CompletionWitness { param([string] $Value) }
            Register-ArgumentCompleter -CommandName Invoke-CompletionWitness -ParameterName Value -ScriptBlock {
                $Host.UI.WriteLine('private completer output')
                {{gate.Call}}
                Start-Sleep -Seconds 20
                'late-result'
            }
            'script output'
            """);
        await using var session = new PowerShellSession("owned-immediate-completer-cancel");
        var invocation = Prepare(session, script, new(8));
        var lease = Acquire(session, invocation);
        var events = await session.ExecuteOwnedDebugInvocationAsync(invocation, token);
        var entry = await ReadStopAsync(events, token);
        Assert.True(lease.TryResume(entry.StopId, DebugResumeActionKind.Continue));
        var stop = await ReadStopAsync(events, token);
        const string draft = "Invoke-CompletionWitness -Value ";
        var completion = lease.CompleteConsoleAsync(stop.StopId, stop.ActiveFrameIndex, draft, draft.Length, completionToken.Token);
        try
        {
            await gate.Entered.WaitAsync(TimeSpan.FromSeconds(4), token);
            Assert.False(lease.TryResume(stop.StopId, DebugResumeActionKind.Continue));
            Assert.False(lease.TryDetach(stop.StopId));
            Assert.False(await lease.TryEvaluateConsoleAsync(new(Guid.NewGuid(), stop.StopId, stop.ActiveFrameIndex, "42"), token));
            await completionToken.CancelAsync();
            Assert.False(completion.IsCompleted);
            Assert.False(lease.TryResume(stop.StopId, DebugResumeActionKind.StepOver));
        }
        finally
        {
            gate.Release();
        }
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => completion.WaitAsync(TimeSpan.FromSeconds(4), token));
        Assert.False(events.TryPeek(out _));
        Assert.True(lease.TryResume(stop.StopId, DebugResumeActionKind.Continue));
        Assert.Equal("script output", Assert.Single((await FinishAsync(events, token)).OutputObjects));
    }

    [Fact]
    public async Task ImmediateEvaluatesTheCapturedCallerAndNeverPublishesIntoScriptOutput()
    {
        using var deadline = Deadline();
        var token = deadline.Token;
        using var script = new Script("function Get-Reading {\n    $reading = 20\n    $reading\n}\n$reading = 10\nGet-Reading\n$reading\n");
        await using var session = new PowerShellSession("owned-console");
        var invocation = Prepare(session, script, new(3));
        var lease = Acquire(session, invocation);
        var events = await session.ExecuteOwnedDebugInvocationAsync(invocation, token);
        var entry = await ReadStopAsync(events, token);
        Assert.True(lease.TryResume(entry.StopId, DebugResumeActionKind.Continue));
        var stop = await ReadStopAsync(events, token);
        var caller = Assert.Single(stop.CallStack, frame => frame.ScriptPath == script.Path && frame.Index != stop.ActiveFrameIndex);
        var request = new DebuggerConsoleRequest(Guid.NewGuid(), stop.StopId, caller.Index,
            "$reading; $Host.UI.WriteLine('private host'); Clear-Host; 'x' * 20000; throw 'after limit'");
        Assert.False(await lease.TryEvaluateConsoleAsync(request with { StopId = entry.StopId }, token));
        Assert.False(await lease.TryEvaluateConsoleAsync(request with { FrameIndex = 975 }, token));
        Assert.True(await lease.TryEvaluateConsoleAsync(request, token));
        var captured = await ReadImmediateAsync(events, request, token);
        Assert.Equal(OwnedDebuggerConsoleEventKind.Started, captured[0].Kind);
        Assert.Equal(OwnedDebuggerConsoleEventKind.Completed, captured[^1].Kind);
        Assert.Contains(captured, item => item.Text == "10\n");
        Assert.Contains(captured, item => item.Text == "private host\n");
        Assert.Single(captured, item => item.Kind == OwnedDebuggerConsoleEventKind.Clear);
        Assert.Single(captured, item => item.Text.Contains("[Immediate output limit reached]", StringComparison.Ordinal));
        Assert.InRange(captured.Sum(item => item.Text.Length), 8192, 8240);
        var controls = request with { SubmissionId = Guid.NewGuid(), CommandText = "continue" };
        Assert.True(await lease.TryEvaluateConsoleAsync(controls, token));
        var advice = await ReadImmediateAsync(events, controls, token);
        Assert.Contains(advice, item => item.Text.StartsWith("Use the debugger controls", StringComparison.Ordinal));
        var many = request with { SubmissionId = Guid.NewGuid(), CommandText = "Write-Host 'host once'; 1..3000" };
        Assert.True(await lease.TryEvaluateConsoleAsync(many, token));
        var capped = await ReadImmediateAsync(events, many, token);
        Assert.Single(capped, item => item.Text == "host once\n");
        Assert.Single(capped, item => item.Text.Contains("[Immediate output limit reached]", StringComparison.Ordinal));
        Assert.True(capped.Count <= 131);
        Assert.True(lease.TryResume(stop.StopId, DebugResumeActionKind.Continue));
        var later = new List<SessionEvent>();
        await foreach (var item in events.ReadAllAsync(token))
        {
            later.Add(item);
        }
        Assert.Empty(later.OfType<ErrorReceivedEvent>());
        Assert.Equal(new object[] { 20, 10 }, Assert.Single(later.OfType<ExecutionCompletedEvent>()).Summary.OutputObjects);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ImmediateKeepsTheStopUntilItsExactNestedPipelineUnwinds(bool dispose)
    {
        using var deadline = Deadline();
        var token = deadline.Token;
        using var owner = CancellationTokenSource.CreateLinkedTokenSource(token);
        using var gate = new DebuggerPauseTestGate();
        using var script = new Script("'script output'\n");
        await using var session = new PowerShellSession("owned-console-cancel");
        var invocation = Prepare(session, script);
        var lease = Acquire(session, invocation);
        var events = await session.ExecuteOwnedDebugInvocationAsync(invocation, owner.Token);
        var stop = await ReadStopAsync(events, token);
        var request = new DebuggerConsoleRequest(Guid.NewGuid(), stop.StopId, stop.ActiveFrameIndex,
            $"'before block'; {gate.Call}; Start-Sleep -Seconds 20; 'not reached'");
        var evaluating = lease.TryEvaluateConsoleAsync(request, token);
        Task? closing = null;
        IReadOnlyList<OwnedDebuggerConsoleEvent> streamed;
        try
        {
            await gate.Entered.WaitAsync(TimeSpan.FromSeconds(4), token);
            var started = Assert.IsType<OwnedDebuggerConsoleEvent>(await events.ReadAsync(token));
            Assert.Equal(OwnedDebuggerConsoleEventKind.Started, started.Kind);
            var output = Assert.IsType<OwnedDebuggerConsoleEvent>(await events.ReadAsync(token));
            Assert.Equal("before block\n", output.Text);
            Assert.False(evaluating.IsCompleted);
            Assert.False(await lease.TryInterruptConsoleAsync(stop.StopId + 1, request.SubmissionId));
            Assert.False(await lease.TryInterruptConsoleAsync(stop.StopId, Guid.NewGuid()));
            Assert.False(lease.TryResume(stop.StopId, DebugResumeActionKind.StepOver));
            Assert.False(lease.TryDetach(stop.StopId));
            Assert.False(await lease.TryEvaluateConsoleAsync(request with { SubmissionId = Guid.NewGuid() }, token));
            Assert.Null(await lease.TryReadWatchAsync(stop.StopId, stop.ActiveFrameIndex, "42",
                DebuggerWatchEvaluationMode.Explicit, token, Guid.NewGuid()));
            if (dispose)
            {
                await owner.CancelAsync();
                closing = session.DisposeAsync().AsTask();
            }
            else
            {
                Assert.True(await lease.TryInterruptConsoleAsync(stop.StopId, request.SubmissionId));
                Assert.False(lease.TryResume(stop.StopId, DebugResumeActionKind.Continue));
            }
        }
        finally
        {
            gate.Release();
        }

        Assert.True(await evaluating.WaitAsync(TimeSpan.FromSeconds(4), token));
        streamed = await ReadImmediateAsync(events, request, token);
        Assert.Equal(OwnedDebuggerConsoleEventKind.Canceled, streamed[^1].Kind);
        Assert.DoesNotContain(streamed, item => item.Text.Contains("not reached", StringComparison.Ordinal));
        if (closing is not null)
        {
            await closing.WaitAsync(TimeSpan.FromSeconds(4), token);
        }
        else
        {
            Assert.False(await lease.TryInterruptConsoleAsync(stop.StopId, request.SubmissionId));
            Assert.True(lease.TryResume(stop.StopId, DebugResumeActionKind.Continue));
        }
    }

    private static async Task<IReadOnlyList<OwnedDebuggerConsoleEvent>> ReadImmediateAsync(
        ChannelReader<SessionEvent> reader, DebuggerConsoleRequest request, CancellationToken token)
    {
        var rows = new List<OwnedDebuggerConsoleEvent>();
        await foreach (var item in reader.ReadAllAsync(token))
        {
            var row = Assert.IsType<OwnedDebuggerConsoleEvent>(item);
            Assert.Equal(request.StopId, row.StopId);
            Assert.Equal(request.SubmissionId, row.SubmissionId);
            rows.Add(row);
            if (row.Kind is OwnedDebuggerConsoleEventKind.Completed or OwnedDebuggerConsoleEventKind.Canceled)
            {
                return rows;
            }
        }
        throw new InvalidOperationException("Immediate did not reach a terminal event.");
    }

    [Fact]
    public async Task OwnedWatchReadsTheExactActiveOrCallerFrameWithoutReturningLiveObjects()
    {
        using var deadline = Deadline();
        var token = deadline.Token;
        using var script = new Script("function Get-Reading {\n    $reading = 20\n    $status = @{ Count = 7 }\n    $reading\n}\n$reading = 10\nGet-Reading\n$reading\n");
        await using var session = new PowerShellSession("owned-watch");
        var invocation = Prepare(session, script, new(4));
        var lease = Acquire(session, invocation);
        var events = await session.ExecuteOwnedDebugInvocationAsync(invocation, token);
        var entry = await ReadStopAsync(events, token);
        Assert.True(lease.TryResume(entry.StopId, DebugResumeActionKind.Continue));
        var stop = await ReadStopAsync(events, token);
        Assert.Equal(4, stop.Line);
        var active = Assert.Single(stop.CallStack, frame => frame.Index == stop.ActiveFrameIndex);
        var caller = Assert.Single(stop.CallStack, frame => frame.ScriptPath == script.Path && frame.Index != active.Index);
        Assert.True(active.HasVerifiedLocalScope);
        Assert.True(caller.HasVerifiedLocalScope);
        Assert.Null(await lease.TryReadWatchAsync(entry.StopId, active.Index, "$reading", DebuggerWatchEvaluationMode.Automatic, token));
        Assert.Null(await lease.TryReadWatchAsync(stop.StopId, 999, "$reading", DebuggerWatchEvaluationMode.Automatic, token));
        Assert.Null(await session.TryEvaluatePausedWatchAsync(stop.StopId, "$reading", active.Index, DebuggerWatchEvaluationMode.Explicit, token));
        Assert.Equal(new("20", OwnedDebuggerWatchValueKind.Value), await ReadAsync(active.Index, "$reading"));
        Assert.Equal(new("10", OwnedDebuggerWatchValueKind.Value), await ReadAsync(caller.Index, "$reading"));
        Assert.Equal(new("7", OwnedDebuggerWatchValueKind.Value), await ReadAsync(active.Index, "$status['Count']"));
        Assert.Equal(OwnedDebuggerWatchValueKind.ManualOnly, (await ReadAsync(active.Index, "$($global:WatchWitness = 1)"))?.Kind);
        Assert.Equal(OwnedDebuggerWatchValueKind.ManualOnly, (await ReadAsync(active.Index, "$global:WatchWitness"))?.Kind);
        Assert.Equal(new("20", OwnedDebuggerWatchValueKind.Value), await ReadAsync(caller.Index, "$reading * 2", DebuggerWatchEvaluationMode.Explicit));
        var longValue = Assert.IsType<OwnedDebuggerWatchValue>(await ReadAsync(active.Index, "'x' * 5000", DebuggerWatchEvaluationMode.Explicit));
        Assert.Equal(OwnedDebuggerWatchValueKind.Value, longValue.Kind);
        Assert.Equal(OwnedDebuggerWatchValue.TextLimit, longValue.Text.Length);
        Assert.EndsWith("...", longValue.Text);
        var failure = Assert.IsType<OwnedDebuggerWatchValue>(await ReadAsync(active.Index, "$(throw 'watch-only-error')",
            DebuggerWatchEvaluationMode.Explicit));
        Assert.Equal(OwnedDebuggerWatchValueKind.Error, failure.Kind);
        Assert.Contains("watch-only-error", failure.Text);
        Assert.True(lease.TryResume(stop.StopId, DebugResumeActionKind.Continue));
        Assert.Null(await lease.TryReadWatchAsync(stop.StopId, active.Index, "$reading", DebuggerWatchEvaluationMode.Automatic, token));
        var tail = new List<SessionEvent>();
        await foreach (var item in events.ReadAllAsync(token))
        {
            tail.Add(item);
        }
        var summary = Assert.Single(tail.OfType<ExecutionCompletedEvent>()).Summary;
        Assert.Empty(summary.Errors);
        Assert.DoesNotContain(tail, item => item is ErrorReceivedEvent error && error.Text.Contains("watch-only-error", StringComparison.Ordinal));
        Assert.Equal(new object[] { 20, 10 }, summary.OutputObjects);

        Task<OwnedDebuggerWatchValue?> ReadAsync(int frameIndex, string expression,
            DebuggerWatchEvaluationMode mode = DebuggerWatchEvaluationMode.Automatic) =>
            lease.TryReadWatchAsync(stop.StopId, frameIndex, expression, mode, token);
    }

    [Fact]
    public async Task CancelOwnedWatchInterruptsOnlyItsPipelineAndKeepsTheOriginalStopUsable()
    {
        using var deadline = Deadline();
        var token = deadline.Token;
        using var started = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        using var script = new Script("'script output'\n");
        await using var session = new PowerShellSession("owned-watch-interrupt");
        session.NativeRunspace.SessionStateProxy.SetVariable("WatchStarted", started);
        session.NativeRunspace.SessionStateProxy.SetVariable("WatchRelease", release);
        var invocation = Prepare(session, script);
        var lease = Acquire(session, invocation);
        var events = await session.ExecuteOwnedDebugInvocationAsync(invocation, token);
        var stop = await ReadStopAsync(events, token);
        var id = Guid.NewGuid();
        var reading = lease.TryReadWatchAsync(stop.StopId, stop.ActiveFrameIndex,
            "$(16; $global:WatchStarted.Set(); Microsoft.PowerShell.Utility\\Start-Sleep -Seconds 15; 42)",
            DebuggerWatchEvaluationMode.Explicit, token, id);
        Assert.True(await Task.Run(() => started.Wait(TimeSpan.FromSeconds(5), token), token));
        Assert.False(await lease.TryInterruptWatchAsync(stop.StopId + 1, id));
        Assert.False(await lease.TryInterruptWatchAsync(stop.StopId, Guid.NewGuid()));
        Assert.False(lease.TryResume(stop.StopId, DebugResumeActionKind.StepOver));
        Assert.True(await lease.TryInterruptWatchAsync(stop.StopId, id));
        Assert.Equal(OwnedDebuggerWatchValueKind.Canceled, (await reading.WaitAsync(TimeSpan.FromSeconds(3), token))?.Kind);
        Assert.False(await lease.TryInterruptWatchAsync(stop.StopId, id));
        started.Reset();
        var nextRead = lease.TryReadWatchAsync(stop.StopId, stop.ActiveFrameIndex,
            "$($global:WatchStarted.Set(); [void]$global:WatchRelease.Wait(8000); 7 * 3)",
            DebuggerWatchEvaluationMode.Explicit, token, Guid.NewGuid());
        try
        {
            Assert.True(await Task.Run(() => started.Wait(TimeSpan.FromSeconds(5), token), token));
            Assert.False(await lease.TryInterruptWatchAsync(stop.StopId, id));
        }
        finally
        {
            release.Set();
        }
        Assert.Equal(new("21", OwnedDebuggerWatchValueKind.Value), await nextRead);
        Assert.True(lease.TryResume(stop.StopId, DebugResumeActionKind.Continue));
        var tail = new List<SessionEvent>();
        await foreach (var item in events.ReadAllAsync(token))
        {
            tail.Add(item);
        }
        Assert.DoesNotContain(tail, item => item is DebuggerStoppedEvent or ErrorReceivedEvent);
        Assert.Equal("script output", Assert.Single(Assert.Single(tail.OfType<ExecutionCompletedEvent>()).Summary.OutputObjects));
    }

    [Fact]
    public async Task OwnedExplicitWatchReservesTheNativeStopUntilItsEvaluationReturns()
    {
        using var deadline = Deadline();
        var token = deadline.Token;
        using var release = new ManualResetEventSlim();
        using var started = new ManualResetEventSlim();
        using var script = new Script("'script output'\n");
        await using var session = new PowerShellSession("owned-watch-admission");
        session.NativeRunspace.SessionStateProxy.SetVariable("WatchStarted", started);
        session.NativeRunspace.SessionStateProxy.SetVariable("WatchRelease", release);
        var invocation = Prepare(session, script);
        var lease = Acquire(session, invocation);
        var events = await session.ExecuteOwnedDebugInvocationAsync(invocation, token);
        var stop = await ReadStopAsync(events, token);
        var id = Guid.NewGuid();
        var reading = lease.TryReadWatchAsync(stop.StopId, stop.ActiveFrameIndex,
            "$($global:WatchStarted.Set(); [void]$global:WatchRelease.Wait(8000); 42)",
            DebuggerWatchEvaluationMode.Explicit, token, id);
        try
        {
            Assert.True(await Task.Run(() => started.Wait(TimeSpan.FromSeconds(5), token), token));
            Assert.False(lease.TryResume(stop.StopId, DebugResumeActionKind.StepOver));
            Assert.False(lease.TryDetach(stop.StopId));
            Assert.True(await lease.TryInterruptWatchAsync(stop.StopId, id));
            Assert.False(reading.IsCompleted);
            Assert.False(lease.TryResume(stop.StopId, DebugResumeActionKind.StepOver));
        }
        finally
        {
            release.Set();
        }
        Assert.Equal(OwnedDebuggerWatchValueKind.Canceled, (await reading)?.Kind);
        Assert.True(lease.TryResume(stop.StopId, DebugResumeActionKind.Continue));
        var tail = new List<SessionEvent>();
        await foreach (var item in events.ReadAllAsync(token))
        {
            tail.Add(item);
        }
        Assert.Equal("script output", Assert.Single(Assert.Single(tail.OfType<ExecutionCompletedEvent>()).Summary.OutputObjects));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task OwnedTracepointCapturesBeforeAnEntryOrSteppedStatementExactlyOnce(int tracedLine)
    {
        using var deadline = Deadline();
        var token = deadline.Token;
        using var script = new Script("$value = 'before'\n$value = 'after'\n$value\n");
        await using var owner = new PowerShellSession("owned-stepped-trace");
        var invocation = Prepare(owner, script, new(tracedLine, Tracepoint: new("before-line", ["value", "$?"])));
        var lease = Acquire(owner, invocation);
        var reader = await owner.ExecuteOwnedDebugInvocationAsync(invocation, token);
        var entry = await ReadStopAsync(reader, token, noTraceHits: true);
        Assert.Equal((script.Path, 1), (entry.ScriptPath, entry.Line));
        var stop = entry;
        if (tracedLine == 2)
        {
            Assert.True(lease.TryResume(entry.StopId, DebugResumeActionKind.StepInto));
            stop = await ReadStopAsync(reader, token, noTraceHits: true);
            Assert.Equal((script.Path, 2), (stop.ScriptPath, stop.Line));
            Assert.NotEqual(entry.StopId, stop.StopId);
        }
        Assert.False(stop.WasOwnedScriptBreakpoint);
        Assert.True(lease.TryResume(stop.StopId, DebugResumeActionKind.Continue));

        var events = new List<SessionEvent>();
        await foreach (var item in reader.ReadAllAsync(token))
        {
            Assert.IsNotType<DebuggerStoppedEvent>(item);
            events.Add(item);
        }
        var summary = Assert.Single(events.OfType<ExecutionCompletedEvent>()).Summary;
        Assert.Empty(summary.Errors);
        Assert.Equal("after", Assert.Single(summary.OutputObjects));
        var capture = Assert.Single(events.OfType<TracepointHitEvent>());
        Assert.IsType<DebuggerResumedEvent>(events[events.IndexOf(capture) + 1]);
        var hit = capture.Hit;
        Assert.Equal((script.Path, tracedLine, "before-line"), (hit.Path, hit.Line, hit.Message));
        Assert.Equal(0, hit.HitCount);
        Assert.Equal(1, hit.OwnedVisit);
        var variable = hit.Values[0];
        Assert.Equal(tracedLine == 2, variable.IsAvailable);
        if (tracedLine == 2)
        {
            Assert.Equal("before", variable.DisplayValue);
        }
        Assert.False(hit.Values[1].IsAvailable);
    }

    [Fact]
    public async Task OwnedStoredPathTemplatesUseTheBeforeStatementValueWhenStepping()
    {
        using var deadline = Deadline();
        var token = deadline.Token;
        using var script = new Script("$row = [pscustomobject]@{ Count = 41 }\n$row.Count = 42\n$row.Count\n");
        await using var owner = new PowerShellSession("owned-template-trace");
        var config = new TracepointInfo("Count: {0}", ["$row.Count"]) { UseCapturePlaceholders = true };
        var invocation = Assert.IsType<OwnedDebugInvocation>(owner.PrepareOwnedDebugInvocation(script.Path, script.Text,
            [new(2, Tracepoint: config), new(3, Tracepoint: config)]));
        var lease = Acquire(owner, invocation);
        var reader = await owner.ExecuteOwnedDebugInvocationAsync(invocation, token);
        var entry = await ReadStopAsync(reader, token, noTraceHits: true);
        Assert.True(lease.TryResume(entry.StopId, DebugResumeActionKind.StepInto));
        var stop = await ReadStopAsync(reader, token, noTraceHits: true);
        Assert.Equal(2, stop.Line);
        Assert.True(lease.TryResume(stop.StopId, DebugResumeActionKind.Continue));

        var hits = new List<TracepointHit>();
        await foreach (var item in reader.ReadAllAsync(token))
        {
            Assert.IsNotType<DebuggerStoppedEvent>(item);
            Assert.IsNotType<ErrorReceivedEvent>(item);
            if (item is TracepointHitEvent trace) hits.Add(trace.Hit);
        }
        Assert.Equal(new[] { (2, "Count: 41", 0), (3, "Count: 42", 1) }, hits.Select(hit => (hit.Line, hit.Message, hit.HitCount)));
        Assert.All(hits, hit => Assert.Equal(1, hit.OwnedVisit));
    }

    [Fact]
    public async Task SteppedAndNativeVisitsToTheSameOwnedTracepointStayDistinct()
    {
        using var deadline = Deadline();
        var token = deadline.Token;
        using var script = new Script("'entry'\n1,2 | ForEach-Object {\n    $_\n}\n'after'\n");
        await using var owner = new PowerShellSession("owned-mixed-trace-dispatch");
        var invocation = Prepare(owner, script, new(3, Tracepoint: new("iteration", ["$_", "$PSItem"])));
        var lease = Acquire(owner, invocation);
        var reader = await owner.ExecuteOwnedDebugInvocationAsync(invocation, token);
        var stop = await ReadStopAsync(reader, token, noTraceHits: true);
        Assert.Equal(1, stop.Line);
        Assert.True(lease.TryResume(stop.StopId, DebugResumeActionKind.StepInto));
        stop = await ReadStopAsync(reader, token, noTraceHits: true);
        Assert.Equal(2, stop.Line);
        for (var step = 0; step < 5 && stop.Line == 2; step++)
        {
            Assert.True(lease.TryResume(stop.StopId, DebugResumeActionKind.StepInto));
            stop = await ReadStopAsync(reader, token, noTraceHits: true);
        }
        Assert.Equal((script.Path, 3), (stop.ScriptPath, stop.Line));
        Assert.False(stop.WasOwnedScriptBreakpoint);
        Assert.True(lease.TryResume(stop.StopId, DebugResumeActionKind.Continue));

        var captured = new List<TracepointHit>();
        ExecutionCompletedEvent? completion = null;
        await foreach (var item in reader.ReadAllAsync(token))
        {
            Assert.IsNotType<DebuggerStoppedEvent>(item);
            if (item is TracepointHitEvent trace) captured.Add(trace.Hit);
            if (item is ExecutionCompletedEvent completed) completion = completed;
        }
        Assert.NotNull(completion);
        Assert.Empty(completion.Summary.Errors);
        Assert.Equal(new object[] { "entry", 1, 2, "after" }, completion.Summary.OutputObjects);
        Assert.Equal(new int?[] { 1, 2 }, captured.Select(hit => hit.OwnedVisit));
        Assert.Equal(new[] { 0, 1 }, captured.Select(hit => hit.HitCount));
        Assert.Equal(new[] { "1", "1", "2", "2" }, captured.SelectMany(hit => hit.Values).Select(value => value.DisplayValue));
        Assert.Single(captured.Select(hit => hit.BreakpointId).Distinct());
    }

    [Fact]
    public async Task SteppedTracepointDoesNotCaptureSamePathAndLocationFromAReplacedScript()
    {
        using var deadline = Deadline();
        var token = deadline.Token;
        using var script = new Script("'outer entry'\n& $PSCommandPath\n'approved original line'\n");
        const string replacement = "'replacement entry'\n'replacement middle'\n'unreviewed substitute'\n";
        await using var owner = new PowerShellSession("owned-stale-stepped-trace");
        var invocation = Prepare(owner, script, new(3, Tracepoint: new("approved only", [])));
        var lease = Acquire(owner, invocation);
        var reader = await owner.ExecuteOwnedDebugInvocationAsync(invocation, token);
        var stop = await ReadStopAsync(reader, token, noTraceHits: true);
        Assert.Equal((script.Path, 1), (stop.ScriptPath, stop.Line));
        await File.WriteAllTextAsync(script.Path, replacement, token);
        var debugger = owner.NativeRunspace.Debugger;
        var point = Assert.IsType<LineBreakpoint>(Assert.Single(debugger.GetBreakpoints()));
        var replacementBindings = 0;
        debugger.DebuggerStop += (_, args) =>
        {
            if (OwnedDebuggerNativeContext.GetSteppedLineHit(debugger, args, point) is { } binding &&
                binding.Position.StartScriptPosition.GetFullScript() == replacement)
            {
                Interlocked.Increment(ref replacementBindings);
            }
        };

        string? StoppedSource() => stop.CallStack.Single(frame => frame.Index == stop.ActiveFrameIndex).DataTips?.SourceText;
        for (var step = 0; step < 6 && (stop.Line != 3 || StoppedSource() != replacement); step++)
        {
            Assert.True(lease.TryResume(stop.StopId, DebugResumeActionKind.StepInto));
            stop = await ReadStopAsync(reader, token, noTraceHits: true);
        }

        Assert.Equal((script.Path, 3, 1), (stop.ScriptPath, stop.Line, stop.Column));
        Assert.Equal(replacement, StoppedSource());
        Assert.True(lease.TryResume(stop.StopId, DebugResumeActionKind.Continue));
        var events = new List<SessionEvent>();
        await foreach (var item in reader.ReadAllAsync(token))
        {
            Assert.IsNotType<DebuggerStoppedEvent>(item);
            events.Add(item);
        }
        var summary = Assert.Single(events.OfType<ExecutionCompletedEvent>()).Summary;
        Assert.Empty(summary.Errors);
        Assert.Equal(new object[] { "outer entry", "replacement entry", "replacement middle", "unreviewed substitute", "approved original line" },
            summary.OutputObjects);
        // PowerShell rebinds the point to the substitute's compiled array. The
        // native step witness still matches it, but the approved text does not.
        Assert.Equal(1, Volatile.Read(ref replacementBindings));
        Assert.DoesNotContain(events, item => item is TracepointHitEvent);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OwnedTraceDoesNotCaptureTheEngineInjectedStopContext(bool step)
    {
        using var deadline = Deadline();
        var token = deadline.Token;
        using var script = new Script("'entry'\n$null -eq $PSDebugContext\n");
        await using var owner = new PowerShellSession("owned-trace-no-injected-locals");
        var invocation = Prepare(owner, script, new(2, Tracepoint: new("debug context", ["$pSdebugContext"])));
        var lease = Acquire(owner, invocation);
        var reader = await owner.ExecuteOwnedDebugInvocationAsync(invocation, token);
        var stop = await ReadStopAsync(reader, token, noTraceHits: true);
        Assert.Equal(1, stop.Line);
        if (step)
        {
            Assert.True(lease.TryResume(stop.StopId, DebugResumeActionKind.StepInto));
            stop = await ReadStopAsync(reader, token, noTraceHits: true);
            Assert.Equal(2, stop.Line);
        }
        Assert.True(lease.TryResume(stop.StopId, DebugResumeActionKind.Continue));
        var events = new List<SessionEvent>();
        await foreach (var item in reader.ReadAllAsync(token)) events.Add(item);
        Assert.DoesNotContain(events, item => item is DebuggerStoppedEvent or ErrorReceivedEvent);
        Assert.Equal(new object[] { "entry", true }, Assert.Single(events.OfType<ExecutionCompletedEvent>()).Summary.OutputObjects);
        var value = Assert.Single(Assert.Single(events.OfType<TracepointHitEvent>()).Hit.Values);
        Assert.False(value.IsAvailable);
    }

    [Theory]
    [InlineData("stop")]
    [InlineData("detach")]
    [InlineData("cancel")]
    public async Task RetiringAnExactSteppedTraceStopDoesNotPublishItsSnapshot(string decision)
    {
        using var deadline = Deadline();
        var token = deadline.Token;
        using var cancellation = new CancellationTokenSource();
        using var script = new Script("'earlier'\n'only if continued'\n");
        await using var owner = new PowerShellSession("owned-retired-trace");
        var invocation = Prepare(owner, script, new(2, Tracepoint: new("not published", [])));
        var lease = Acquire(owner, invocation);
        var reader = await owner.ExecuteOwnedDebugInvocationAsync(invocation, cancellation.Token);
        var entry = await ReadStopAsync(reader, token, noTraceHits: true);
        Assert.True(lease.TryResume(entry.StopId, DebugResumeActionKind.StepInto));
        var step = await ReadStopAsync(reader, token, noTraceHits: true);
        Assert.Equal((script.Path, 2), (step.ScriptPath, step.Line));
        Assert.False(lease.TryResume(entry.StopId, DebugResumeActionKind.Continue));

        switch (decision)
        {
            case "detach":
                Assert.True(lease.TryDetach(step.StopId));
                break;
            case "cancel":
                await cancellation.CancelAsync().WaitAsync(token);
                break;
            default:
                Assert.True(lease.TryResume(step.StopId, DebugResumeActionKind.Stop));
                break;
        }

        var events = new List<SessionEvent>();
        await foreach (var item in reader.ReadAllAsync(token)) events.Add(item);
        Assert.DoesNotContain(events, item => item is TracepointHitEvent or DebuggerStoppedEvent);
        var summary = Assert.Single(events.OfType<ExecutionCompletedEvent>()).Summary;
        Assert.Equal(decision != "detach", summary.WasStopped);
        Assert.Equal(decision == "detach" ? new object[] { "earlier", "only if continued" } : ["earlier"], summary.OutputObjects);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OwnedTracepointsCaptureOnlyWhileTheExactInvocationIsAttached(bool detachAtEntry)
    {
        using var deadline = Deadline();
        var token = deadline.Token;
        using var script = new Script("'entry'\n1,2 | ForEach-Object {\n    $_\n}\n'after'\n");
        await using var owner = new PowerShellSession("owned-typed-tracepoint");
        var names = new[] { "$_", "$PSItem", "$?" };
        var invocation = Prepare(owner, script, new(3, Tracepoint: new("literal $PSItem", names)));
        names[0] = "tampered";
        var lease = Acquire(owner, invocation);
        var reader = await owner.ExecuteOwnedDebugInvocationAsync(invocation, token);
        var entry = await ReadStopAsync(reader, token);
        Assert.Equal(1, entry.Line);
        Assert.True(detachAtEntry ? lease.TryDetach(entry.StopId) : lease.TryResume(entry.StopId, DebugResumeActionKind.Continue));

        var events = new List<SessionEvent>();
        await foreach (var item in reader.ReadAllAsync(token))
        {
            Assert.IsNotType<DebuggerStoppedEvent>(item);
            events.Add(item);
        }
        var summary = Assert.Single(events.OfType<ExecutionCompletedEvent>()).Summary;
        Assert.Equal(new object[] { "entry", 1, 2, "after" }, summary.OutputObjects);
        Assert.Empty(summary.Errors);
        Assert.Empty(owner.GetBreakpointSnapshot());
        var captured = events.OfType<TracepointHitEvent>().Select(item => item.Hit).ToArray();
        if (detachAtEntry)
        {
            Assert.Empty(captured);
            return;
        }
        Assert.Equal(new[] { 1, 2 }, captured.Select(hit => hit.HitCount));
        Assert.All(captured, hit =>
        {
            Assert.Equal((script.Path, 3, "literal $PSItem"), (hit.Path, hit.Line, hit.Message));
            Assert.Equal(new[] { "$_", "$PSItem", "$?" }, hit.Values.Select(value => value.Name));
            Assert.Equal(new[] { hit.HitCount.ToString(), hit.HitCount.ToString(), "True" },
                hit.Values.Select(value => value.DisplayValue));
            Assert.All(hit.Values, value => Assert.True(value.IsAvailable));
        });
    }

    [Fact]
    public async Task OwnedTracepointRejectsMixedStoppingPolicyBeforeScriptEntry()
    {
        using var deadline = Deadline();
        var token = deadline.Token;
        using var script = new Script("'must not run'\n");
        await using var owner = new PowerShellSession("owned-invalid-typed-tracepoint");
        var invocation = Prepare(owner, script, new(1, Condition: "$true", Tracepoint: new("mixed", [])));
        var lease = Acquire(owner, invocation);
        var result = await FinishAsync(await owner.ExecuteOwnedDebugInvocationAsync(invocation, token), token);

        Assert.Empty(result.OutputObjects);
        Assert.Contains("Invalid or duplicate owned breakpoint", result.DebugSourceError, StringComparison.Ordinal);
        Assert.Empty(owner.GetBreakpointSnapshot());
        Assert.Equal(OwnedDebugLeaseEnd.InvocationRetired, await lease.Completion.WaitAsync(token));
    }

    [Fact]
    public async Task DetachWhileOwnedScriptIsRunningPreservesEarlierTraceWithoutCapturingLaterHits()
    {
        using var deadline = Deadline();
        var token = deadline.Token;
        using var script = new Script("""
            'entry'
            $release = Join-Path $PSScriptRoot 'release-trace'
            foreach ($item in 1,2) {
                $item
                while (-not [System.IO.File]::Exists($release)) { Start-Sleep -Milliseconds 20 }
            }
            'tail'
            """);
        await using var owner = new PowerShellSession("owned-running-trace-detach");
        var invocation = Prepare(owner, script, new(4, Tracepoint: new("item", ["item"])));
        var lease = Acquire(owner, invocation);
        var reader = await owner.ExecuteOwnedDebugInvocationAsync(invocation, token);
        var entry = await ReadStopAsync(reader, token);
        Assert.True(lease.TryResume(entry.StopId, DebugResumeActionKind.Continue));

        var path = Path.Combine(Path.GetDirectoryName(script.Path)!, "release-trace");
        try
        {
            TracepointHitEvent? hit = null;
            while (hit is null)
            {
                var item = await reader.ReadAsync(token);
                Assert.IsNotType<DebuggerStoppedEvent>(item);
                hit = item as TracepointHitEvent;
            }
            Assert.Equal("1", Assert.Single(hit.Hit.Values).DisplayValue);
            Assert.True(lease.TryDetach(expectedStopId: null));
        }
        finally
        {
            File.WriteAllText(path, string.Empty);
        }

        var remaining = new List<SessionEvent>();
        await foreach (var item in reader.ReadAllAsync(token)) remaining.Add(item);
        Assert.DoesNotContain(remaining, item => item is TracepointHitEvent or DebuggerStoppedEvent or ErrorReceivedEvent);
        Assert.Equal(new object[] { "entry", 1, 2, "tail" }, Assert.Single(remaining.OfType<ExecutionCompletedEvent>()).Summary.OutputObjects);
        Assert.Equal(OwnedDebugLeaseEnd.Detached, await lease.Completion.WaitAsync(token));
        Assert.Empty(owner.GetBreakpointSnapshot());
    }

    [Theory]
    [InlineData("42", 2)]
    [InlineData("[Math]::Abs(-42)", 1)]
    public async Task OwnedEntryUsesTheFirstNativeSequencePointForASavedParameterDefault(string expression, int expectedLine)
    {
        using var deadline = Deadline();
        var token = deadline.Token;
        using var script = new Script($"param($value = {expression})\n$value\n");
        await using var owner = new PowerShellSession("owned-default-sequence-point");
        var invocation = Prepare(owner, script);
        var lease = Acquire(owner, invocation);
        var events = await owner.ExecuteOwnedDebugInvocationAsync(invocation, token);

        var entry = await ReadEntryAsync(events, token);
        Assert.Equal((script.Path, expectedLine), (entry.ScriptPath, entry.Line));
        Assert.True(lease.TryResume(entry.StopId, DebugResumeActionKind.Continue));
        var result = await FinishAsync(events, token);
        Assert.Empty(result.Errors);
        Assert.Equal(42, Assert.Single(result.OutputObjects));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task CompiledParameterDefaultPublishesEntryBeforeEvaluatingTheDefault(bool advanced, bool stopAtEntry)
    {
        using var deadline = Deadline();
        var token = deadline.Token;
        var prefix = advanced ? "[CmdletBinding()]\n" : "";
        using var script = new Script(prefix + "param($value = $([IO.File]::WriteAllText((Join-Path $PSScriptRoot 'initializer'), 'ran'); [Math]::Abs(-42)))\n$value\n");
        var marker = Path.Combine(Path.GetDirectoryName(script.Path)!, "initializer");
        await using var owner = new PowerShellSession("owned-parameter-default");
        var invocation = Prepare(owner, script);
        var lease = Acquire(owner, invocation);
        var events = await owner.ExecuteOwnedDebugInvocationAsync(invocation, token);

        var entry = await ReadEntryAsync(events, token);
        Assert.Equal((script.Path, advanced ? 2 : 1), (entry.ScriptPath, entry.Line));
        Assert.Equal("param($value = ".Length + 1, entry.Column);
        Assert.Empty(entry.Locals);
        var frame = Assert.Single(entry.CallStack);
        Assert.False(frame.HasVerifiedLocalScope);
        Assert.Equal(script.Text, frame.DataTips?.SourceText);
        Assert.False(File.Exists(marker));
        Assert.True(lease.TryResume(entry.StopId, stopAtEntry ? DebugResumeActionKind.Stop : DebugResumeActionKind.Continue));
        var result = await FinishAsync(events, token);
        if (stopAtEntry)
        {
            Assert.True(result.WasStopped);
            Assert.Empty(result.OutputObjects);
            Assert.False(File.Exists(marker));
            return;
        }
        Assert.Empty(result.Errors);
        Assert.Equal(42, Assert.Single(result.OutputObjects));
        Assert.Equal("ran", File.ReadAllText(marker));
    }

    [Fact]
    public async Task StepBetweenCompiledDefaultsKeepsOnlyTheProvedSource()
    {
        using var deadline = Deadline();
        var token = deadline.Token;
        using var script = new Script("param(\n    $first = [Math]::Abs(-21),\n    $second = [Math]::Abs(-2)\n)\n$first * $second\n");
        await using var owner = new PowerShellSession("owned-step-across-defaults");
        var invocation = Prepare(owner, script);
        var lease = Acquire(owner, invocation);
        var events = await owner.ExecuteOwnedDebugInvocationAsync(invocation, token);

        var entry = await ReadEntryAsync(events, token);
        Assert.Equal((script.Path, 2), (entry.ScriptPath, entry.Line));
        Assert.True(lease.TryResume(entry.StopId, DebugResumeActionKind.StepInto));
        var next = await ReadStopAsync(events, token);
        Assert.Equal((script.Path, 3), (next.ScriptPath, next.Line));
        var active = Assert.Single(next.CallStack);
        Assert.False(active.HasVerifiedLocalScope);
        Assert.Equal(script.Text, active.DataTips?.SourceText);
        Assert.Empty(next.Locals);
        Assert.False(lease.TryResume(entry.StopId, DebugResumeActionKind.Stop));
        Assert.True(lease.TryResume(next.StopId, DebugResumeActionKind.Continue));
        Assert.Equal(42, Assert.Single((await FinishAsync(events, token)).OutputObjects));
    }

    [Fact]
    public async Task SteppingOutOfANestedDefaultStillRecognizesTheNextParameterDefault()
    {
        using var deadline = Deadline();
        var token = deadline.Token;
        using var script = new Script("""
            param(
                $first = $(& {
                    $part = 21
                    $part
                }),
                $second = [Math]::Abs(-2)
            )
            $first * $second
            """);
        await using var owner = new PowerShellSession("owned-default-after-nested-stop");
        var invocation = Prepare(owner, script);
        var lease = Acquire(owner, invocation);
        var events = await owner.ExecuteOwnedDebugInvocationAsync(invocation, token);

        var entry = await ReadEntryAsync(events, token);
        Assert.Equal((script.Path, 2, "Parameter default"), (entry.ScriptPath, entry.Line, entry.FunctionName));
        var next = entry;
        var nestedStops = new List<DebugStopInfo>();
        for (var step = 0; step < 8 && next.Line < 6; step++)
        {
            Assert.True(lease.TryResume(next.StopId, DebugResumeActionKind.StepInto));
            next = await ReadStopAsync(events, token);
            if (next.Line is 3 or 4)
            {
                nestedStops.Add(next);
            }
        }
        Assert.Contains(nestedStops, stop => stop.ScriptPath == script.Path && stop.Line == 3 && stop.FunctionName != "Parameter default");
        var nestedNext = Assert.Single(nestedStops, stop => stop.Line == 4);
        Assert.Contains(nestedNext.Locals, local => local.Name == "part" && Equals(local.RawValue, 21));
        Assert.Equal((script.Path, 6, "Parameter default"), (next.ScriptPath, next.Line, next.FunctionName));
        var frame = Assert.Single(next.CallStack);
        Assert.Equal(script.Text, frame.DataTips?.SourceText);
        Assert.False(frame.HasVerifiedLocalScope);
        Assert.Empty(next.Locals);
        Assert.False(lease.TryResume(nestedNext.StopId, DebugResumeActionKind.Stop));
        Assert.True(lease.TryResume(next.StopId, DebugResumeActionKind.Continue));
        Assert.Equal(42, Assert.Single((await FinishAsync(events, token)).OutputObjects));
    }

    [Theory]
    [InlineData("$_ -eq 2")]
    [InlineData("$PSItem -eq 2")]
    [InlineData("$($before = $_; $_ = 'condition local'; $before -eq 2 -and $PSItem -eq 'condition local')")]
    public async Task OwnedPipelineConditionSeesTheCurrentItemWithoutChangingThePipeline(string condition)
    {
        using var deadline = Deadline();
        var token = deadline.Token;
        using var script = new Script("'entry'\n1,2 | ForEach-Object {\n    $_\n}\n'after'\n");
        await using var owner = new PowerShellSession("owned-condition-pipeline-item");
        var invocation = Prepare(owner, script, new(3, Condition: condition));
        var lease = Acquire(owner, invocation);
        var events = await owner.ExecuteOwnedDebugInvocationAsync(invocation, token);
        var entry = await ReadStopAsync(events, token);
        Assert.True(lease.TryResume(entry.StopId, DebugResumeActionKind.Continue));

        var hit = await ReadStopAsync(events, token);
        Assert.True(hit.WasOwnedScriptBreakpoint);
        Assert.Equal(3, hit.Line);
        Assert.Equal(2, Assert.Single(hit.Breakpoints).HitCount);
        Assert.True(lease.TryResume(hit.StopId, DebugResumeActionKind.Continue));
        Assert.Equal(new object[] { "entry", 1, 2, "after" }, (await FinishAsync(events, token)).OutputObjects);
    }

    [Theory]
    [InlineData(120, false)]
    [InlineData(120, true)]
    [InlineData(260, true)]
    public async Task WideOwnedConditionPreservesTheEngineItemAndDoesNotStopOnFalse(int variableCount, bool stopOnSecondItem)
    {
        using var deadline = Deadline();
        var token = deadline.Token;
        using var script = new Script("$global:seen = @()\n1,2 | ForEach-Object {\n    $_\n}\n$global:seen -join ','\n'after'\n");
        var assignments = string.Join("; ", Enumerable.Range(0, variableCount).Select(i => $"$v{i}={i}"));
        var condition = $"$({assignments}; $null = $v{variableCount - 1}; $global:seen += $_; {(stopOnSecondItem ? "$PSItem -eq 2" : "$false")})";
        await using var owner = new PowerShellSession("owned-wide-condition");
        var invocation = Prepare(owner, script, new(3, Condition: condition));
        var lease = Acquire(owner, invocation);
        var events = await owner.ExecuteOwnedDebugInvocationAsync(invocation, token);
        var entry = await ReadStopAsync(events, token);
        Assert.True(lease.TryResume(entry.StopId, DebugResumeActionKind.Continue));

        if (stopOnSecondItem)
        {
            var hit = await ReadStopAsync(events, token);
            Assert.True(hit.WasOwnedScriptBreakpoint);
            Assert.Equal(3, hit.Line);
            Assert.Equal(2, Assert.Single(hit.Breakpoints).HitCount);
            Assert.True(lease.TryResume(hit.StopId, DebugResumeActionKind.Continue));
        }
        var result = await FinishAsync(events, token);
        Assert.False(result.WasStopped);
        Assert.Null(result.DebugSourceError);
        Assert.Empty(result.Errors);
        Assert.Equal(new object[] { 1, 2, "1,2", "after" }, result.OutputObjects);
        Assert.Equal(OwnedDebugLeaseEnd.InvocationRetired, await lease.Completion.WaitAsync(token));
        Assert.Null(invocation.EvaluatingCondition);
        Assert.Empty(invocation.NativeBreakpoints);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OwnedConditionUsesNativeLookupForInheritedOrUnsetCurrentItem(bool inherited)
    {
        using var deadline = Deadline();
        var token = deadline.Token;
        using var script = new Script("'entry'\nfunction Show-Current {\n" +
            (inherited ? "    $_\n" : "    $null -eq $_\n") + "}\n" +
            (inherited ? "1,2 | ForEach-Object { Show-Current }\n" : "Show-Current\n") + "'after'\n");
        await using var owner = new PowerShellSession("owned-condition-native-item-lookup");
        var condition = inherited ? "$PSItem -eq 2" : "$null -eq $_ -and $null -eq $PSItem";
        var invocation = Prepare(owner, script, new(3, Condition: condition));
        var lease = Acquire(owner, invocation);
        var events = await owner.ExecuteOwnedDebugInvocationAsync(invocation, token);
        var entry = await ReadStopAsync(events, token);
        Assert.True(lease.TryResume(entry.StopId, DebugResumeActionKind.Continue));

        var hit = await ReadStopAsync(events, token);
        Assert.Equal(3, hit.Line);
        Assert.True(hit.WasOwnedScriptBreakpoint);
        Assert.Equal(inherited ? 2 : 1, Assert.Single(hit.Breakpoints).HitCount);
        Assert.True(lease.TryResume(hit.StopId, DebugResumeActionKind.Continue));
        var result = await FinishAsync(events, token);
        Assert.Empty(result.Errors);
        if (inherited)
        {
            Assert.Equal(new object[] { "entry", 1, 2, "after" }, result.OutputObjects);
        }
        else
        {
            Assert.Equal(new object[] { "entry", true, "after" }, result.OutputObjects);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FalseConditionRedirectRestoresTheDefaultBeforeTheNextHitRule(bool redirectToPeer)
    {
        using var deadline = Deadline();
        var token = deadline.Token;
        using var script = new Script("'entry'\n'condition target'\n$global:psaConditionDefault; [runspace]::DefaultRunspace.InstanceId.ToString()\nforeach ($item in 1..3) {\n    $item\n}\n'tail'\n");
        await using var owner = new PowerShellSession("owned-restore-default");
        await using var peer = new PowerShellSession("not-the-owned-runspace");
        var originalId = owner.NativeRunspace.InstanceId.ToString("D");
        var peerId = peer.NativeRunspace.InstanceId.ToString("D");
        var redirect = redirectToPeer
            ? $"(Microsoft.PowerShell.Utility\\Get-Runspace -InstanceId '{peerId}')" : "$null";
        var condition = $"$([runspace]::DefaultRunspace = {redirect}; " +
            "$global:psaConditionDefault = if ($null -eq [runspace]::DefaultRunspace) { 'cleared' } " +
            "else { [runspace]::DefaultRunspace.InstanceId.ToString() }; $false)";
        var rule = new BreakpointHitFilter(BreakpointHitMode.Exactly, 2);
        var invocation = Assert.IsType<OwnedDebugInvocation>(owner.PrepareOwnedDebugInvocation(script.Path, script.Text,
            [new(2, Condition: condition), new(5, rule)]));
        var lease = Acquire(owner, invocation);
        var events = await owner.ExecuteOwnedDebugInvocationAsync(invocation, token);
        var entry = await ReadStopAsync(events, token);
        Assert.True(lease.TryResume(entry.StopId, DebugResumeActionKind.Continue));

        var hit = await ReadStopAsync(events, token);
        Assert.True(hit.WasOwnedScriptBreakpoint);
        Assert.Equal(5, hit.Line);
        Assert.Equal(rule, Assert.Single(hit.Breakpoints).HitFilter);
        Assert.Equal(2, hit.Breakpoints[0].HitCount);
        Assert.Contains(hit.Locals, local => local.Name == "item" && Equals(local.RawValue, 2));
        Assert.True(lease.TryResume(hit.StopId, DebugResumeActionKind.Continue));
        var result = await FinishAsync(events, token);
        Assert.Empty(result.Errors);
        Assert.Equal(new object[] { "entry", "condition target", redirectToPeer ? peerId : "cleared", originalId, 1, 2, 3, "tail" },
            result.OutputObjects);
        Assert.Equal(OwnedDebugLeaseEnd.InvocationRetired, await lease.Completion.WaitAsync(token));
        Assert.Empty(peer.GetBreakpointSnapshot());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LostAmbientProvenanceFailsAnExactCopiedHitWithoutAnAcceptedCondition(bool losesLanguageMode)
    {
        using var deadline = Deadline();
        var token = deadline.Token;
        using var script = new Script(losesLanguageMode
            ? "'entry'\n$executed = 'target executed'\n$executed\n"
            : "'entry'\n'false condition target'\n[runspace]::DefaultRunspace = $null\n$executed = 'target executed'\n$executed\n");
        await using var owner = new PowerShellSession("owned-unverified-copied-hit");
        var condition = losesLanguageMode
            ? "$([runspace]::DefaultRunspace = $null; $ExecutionContext.SessionState.LanguageMode = 'ConstrainedLanguage'; $true)"
            : "$([runspace]::DefaultRunspace = $null; $false)";
        var invocation = Assert.IsType<OwnedDebugInvocation>(owner.PrepareOwnedDebugInvocation(script.Path, script.Text,
            losesLanguageMode ? [new(2, Condition: condition)] : [new(2, Condition: condition), new(4)]));
        var lease = Acquire(owner, invocation);
        var events = await owner.ExecuteOwnedDebugInvocationAsync(invocation, token);
        var entry = await ReadStopAsync(events, token);
        Assert.True(lease.TryResume(entry.StopId, DebugResumeActionKind.Continue));

        var result = await FinishAsync(events, token);
        Assert.True(result.WasStopped);
        Assert.Contains($"could not verify the saved-source breakpoint at line {(losesLanguageMode ? 2 : 4)}", result.DebugSourceError);
        Assert.Equal(losesLanguageMode ? new object[] { "entry" } : new object[] { "entry", "false condition target" }, result.OutputObjects);
        Assert.Null(invocation.EvaluatingCondition);
        Assert.Empty(invocation.NativeBreakpoints);
        Assert.Equal(OwnedDebugLeaseEnd.InvocationRetired, await lease.Completion.WaitAsync(token));
        Assert.Null(invocation.EntryExecutionThread);
        Assert.False(lease.TryDetach(null));
        Assert.False(lease.TryResume(entry.StopId, DebugResumeActionKind.Continue));
    }

    [Fact]
    public async Task TrueConditionThatClearsDefaultRunspaceStillPublishesAVerifiedStop()
    {
        using var deadline = Deadline();
        var token = deadline.Token;
        using var script = new Script("'entry'\n$executed = 'target executed'\n$executed\n");
        await using var owner = new PowerShellSession("owned-condition-lost-provenance");
        var invocation = Prepare(owner, script, new(2, Condition: "$([runspace]::DefaultRunspace=$null; $true)"));
        var lease = Acquire(owner, invocation);
        var events = await owner.ExecuteOwnedDebugInvocationAsync(invocation, token);
        var entry = await ReadStopAsync(events, token);
        Assert.True(lease.TryResume(entry.StopId, DebugResumeActionKind.Continue));

        var hit = await ReadStopAsync(events, token);
        Assert.True(hit.WasOwnedScriptBreakpoint);
        Assert.Equal(2, hit.Line);
        Assert.DoesNotContain(hit.Locals, local => local.Name == "executed");
        Assert.True(lease.TryResume(hit.StopId, DebugResumeActionKind.Continue));
        var result = await FinishAsync(events, token);
        Assert.Empty(result.Errors);
        Assert.Equal(new object[] { "entry", "target executed" }, result.OutputObjects);
        Assert.Equal(OwnedDebugLeaseEnd.InvocationRetired, await lease.Completion.WaitAsync(token));
    }

    [Theory]
    [InlineData("$false")]
    [InlineData("$true")]
    public async Task AnOwnedConditionThatRemovesItsNativeBindingFailsBeforeTheTarget(string outcome)
    {
        using var deadline = Deadline();
        var token = deadline.Token;
        using var script = new Script("'entry'\n'unverified target'\n");
        await using var owner = new PowerShellSession("owned-condition-removes-binding");
        var condition = $"$($debugger = [runspace]::DefaultRunspace.Debugger; $debugger.RemoveBreakpoint($debugger.GetBreakpoints()[0]) > $null; {outcome})";
        var invocation = Prepare(owner, script, new(2, Condition: condition));
        var lease = Acquire(owner, invocation);
        var events = await owner.ExecuteOwnedDebugInvocationAsync(invocation, token);
        var entry = await ReadStopAsync(events, token);
        Assert.True(lease.TryResume(entry.StopId, DebugResumeActionKind.Continue));

        var result = await FinishAsync(events, token);
        Assert.True(result.WasStopped);
        Assert.Contains("could not verify the saved-source breakpoint at line 2", result.DebugSourceError);
        Assert.Equal("entry", Assert.Single(result.OutputObjects));
        Assert.Null(invocation.EvaluatingCondition);
        Assert.Equal(OwnedDebugLeaseEnd.InvocationRetired, await lease.Completion.WaitAsync(token));
    }

    [Fact]
    public async Task OrdinaryUnverifiedStopStillContinuesWithoutAnOwnedAdmission()
    {
        using var deadline = Deadline();
        var token = deadline.Token;
        using var script = new Script("'entry'\n'ordinary target'\n");
        await using var owner = new PowerShellSession("ordinary-unverified-provenance");
        var path = script.Path.Replace("'", "''", StringComparison.Ordinal);
        var setup = await FinishAsync(await owner.ExecuteAsync(new ExecutionRequest(
            $"Set-PSBreakpoint -Script '{path}' -Line 2 -Action {{ [runspace]::DefaultRunspace = $null; break }}"), token), token);
        Assert.Empty(setup.Errors);
        var result = await FinishAsync(await owner.ExecuteAsync(new ExecutionRequest($"& '{path}'"), token), token);
        Assert.False(result.WasStopped);
        Assert.Empty(result.Errors);
        Assert.Equal(new object[] { "entry", "ordinary target" }, result.OutputObjects);
    }

    [Fact]
    public async Task AnUnverifiedNonCopiedPointDoesNotStopTheOwnedInvocation()
    {
        using var deadline = Deadline();
        var token = deadline.Token;
        using var script = new Script("'entry'\n'condition target'\n[runspace]::DefaultRunspace = $null\n'uncopied target'\n");
        await using var owner = new PowerShellSession("owned-uncopied-unverified-hit");
        var other = await owner.AddLineBreakpointAsync(script.Path, 4, token);
        var invocation = Prepare(owner, script, new(2, Condition: "$([runspace]::DefaultRunspace = $null; $false)"));
        var lease = Acquire(owner, invocation);
        var events = await owner.ExecuteOwnedDebugInvocationAsync(invocation, token);
        var entry = await ReadStopAsync(events, token);
        Assert.True(lease.TryResume(entry.StopId, DebugResumeActionKind.Continue));

        var result = await FinishAsync(events, token);
        Assert.False(result.WasStopped);
        Assert.Empty(result.Errors);
        Assert.Equal(new object[] { "entry", "condition target", "uncopied target" }, result.OutputObjects);
        Assert.Equal(other with { HitCount = 1 }, Assert.Single(owner.GetBreakpointSnapshot()));
        Assert.Equal(OwnedDebugLeaseEnd.InvocationRetired, await lease.Completion.WaitAsync(token));
    }

    [Fact]
    public async Task DetachedExecutionKeepsOrdinaryAmbientBehaviorAndNeverEvaluatesCopiedConditions()
    {
        using var deadline = Deadline();
        var token = deadline.Token;
        using var script = new Script("""
            $global:wasEvaluated = $false
            'copied condition target'
            [runspace]::DefaultRunspace = $null
            $null -eq [runspace]::DefaultRunspace
            $global:wasEvaluated
            'ordinary target'
            """);
        await using var owner = new PowerShellSession("owned-detached-ambient");
        var other = await owner.AddLineBreakpointAsync(script.Path, 6, token);
        var invocation = Assert.IsType<OwnedDebugInvocation>(owner.PrepareOwnedDebugInvocation(script.Path, script.Text,
            [new(2, Condition: "$($global:wasEvaluated = $true; $false)"), new(6)]));
        var lease = Acquire(owner, invocation);
        var events = await owner.ExecuteOwnedDebugInvocationAsync(invocation, token);
        var entry = await ReadStopAsync(events, token);
        Assert.True(lease.TryDetach(entry.StopId));

        var result = await FinishAsync(events, token);
        Assert.False(result.WasStopped);
        Assert.Empty(result.Errors);
        Assert.Equal(new object[] { "copied condition target", true, false, "ordinary target" },
            result.OutputObjects.Select(value => value is PSObject wrapped ? wrapped.BaseObject : value));
        Assert.Equal(other with { HitCount = 1 }, Assert.Single(owner.GetBreakpointSnapshot()));
        Assert.Equal(OwnedDebugLeaseEnd.Detached, await lease.Completion.WaitAsync(token));
    }

    [Fact]
    public async Task ClearingDefaultRunspaceInAFalseConditionDoesNotStrandDetach()
    {
        using var deadline = Deadline();
        var token = deadline.Token;
        using var gate = new DebuggerPauseTestGate();
        using var script = new Script($"'entry'\n'condition target'\n{gate.Call}\n'after detach'\n");
        await using var owner = new PowerShellSession("owned-condition-mutable-default");
        var invocation = Prepare(owner, script, new(2, Condition: "$([runspace]::DefaultRunspace = $null; $false)"));
        var lease = Acquire(owner, invocation);
        var events = await owner.ExecuteOwnedDebugInvocationAsync(invocation, token);
        var entry = await ReadStopAsync(events, token);
        Assert.True(lease.TryResume(entry.StopId, DebugResumeActionKind.Continue));
        try
        {
            await gate.Entered.WaitAsync(token);
            Assert.True(lease.TryDetach(null));
            Assert.Null(invocation.EvaluatingCondition);
        }
        finally
        {
            gate.Release();
        }
        var result = await FinishAsync(events, token);
        Assert.Empty(result.Errors);
        Assert.Equal(new object[] { "entry", "condition target", "after detach" }, result.OutputObjects);
        Assert.Equal(OwnedDebugLeaseEnd.Detached, await lease.Completion.WaitAsync(token));
    }

    [Fact]
    public async Task AnAmbiguousReviewedConditionalLineRejectsTheEntirePlanBeforeLaunch()
    {
        using var deadline = Deadline();
        var token = deadline.Token;
        using var script = new Script("'entry'\n$a=1; $a=2\n$a\n");
        await using var owner = new PowerShellSession("owned-ambiguous-condition");
        var invocation = Assert.IsType<OwnedDebugInvocation>(owner.PrepareOwnedDebugInvocation(script.Path, script.Text,
            [new(1), new(2, Condition: "$true")]));
        var lease = Acquire(owner, invocation);
        var result = await FinishAsync(await owner.ExecuteOwnedDebugInvocationAsync(invocation, token), token);
        Assert.Contains("conditional breakpoint at line 2 requires exactly one executable statement", result.DebugSourceError);
        Assert.Empty(result.OutputObjects);
        Assert.Empty(owner.GetBreakpointSnapshot());
        Assert.Equal(OwnedDebugLeaseEnd.InvocationRetired, await lease.Completion.WaitAsync(token));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task ShutdownBeforeCommitVetoesLaunchAndShutdownAfterCommitPreventsTheFirstStatement(bool disposeOwner, bool afterCommit)
    {
        using var deadline = Deadline();
        var token = deadline.Token;
        using var cancelOwner = new CancellationTokenSource();
        using var script = new Script("[IO.File]::WriteAllText(($PSCommandPath + '.executed'), 'unexpected')\n'condition target'\n");
        var marker = script.Path + ".executed";
        await using var owner = new PowerShellSession("owned-cancel-during-set");
        var debugger = owner.NativeRunspace.Debugger;
        var set = new TaskCompletionSource<LineBreakpoint>(TaskCreationOptions.RunContinuationsAsynchronously);
        var removed = new TaskCompletionSource<Breakpoint>(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var enteredRunning = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseRunning = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var invocation = Prepare(owner, script, new(2, Condition: "$true"));
        var lease = Acquire(owner, invocation);
        var running = 0;
        debugger.BreakpointUpdated += HoldSet;
        try
        {
            var events = await owner.ExecuteOwnedDebugInvocationAsync(invocation, disposeOwner ? CancellationToken.None : cancelOwner.Token);
            var point = await set.Task.WaitAsync(token);
            var pipeline = Assert.IsType<NativePowerShell>(invocation.Pipeline);
            pipeline.InvocationStateChanged += (_, args) =>
            {
                if (args.InvocationStateInfo.State == PSInvocationState.Running)
                {
                    Interlocked.Increment(ref running);
                    if (afterCommit)
                    {
                        enteredRunning.TrySetResult();
                        releaseRunning.Task.WaitAsync(token).GetAwaiter().GetResult();
                    }
                }
            };
            if (afterCommit)
            {
                release.TrySetResult();
                await enteredRunning.Task.WaitAsync(token);
            }
            Assert.Equal(afterCommit, invocation.LaunchCommitted);
            Task shutdown;
            if (disposeOwner)
            {
                shutdown = Task.Run(() => owner.DisposeAsync().AsTask(), token);
                while (!owner.OwnedLaunchDisposalRequested)
                {
                    await Task.Delay(1, token);
                }
                Assert.False(cancelOwner.IsCancellationRequested);
                Assert.False(shutdown.IsCompleted);
            }
            else
            {
                shutdown = cancelOwner.CancelAsync();
                Assert.True(cancelOwner.IsCancellationRequested);
            }
            release.TrySetResult();
            releaseRunning.TrySetResult();
            await shutdown.WaitAsync(token);
            var result = await FinishAsync(events, token);
            Assert.Equal(afterCommit ? 1 : 0, Volatile.Read(ref running));
            Assert.True(result.WasStopped);
            Assert.Empty(result.Errors);
            Assert.Empty(result.OutputObjects);
            Assert.False(File.Exists(marker));
            Assert.Same(point, await removed.Task.WaitAsync(token));
            Assert.Empty(owner.GetBreakpointSnapshot());
            Assert.Null(OwnedBreakpointHitAction.GetRegisteredBinding(point));
            Assert.Empty(invocation.NativeBreakpoints);
            Assert.Equal(OwnedDebugLeaseEnd.InvocationRetired, await lease.Completion.WaitAsync(token));
        }
        finally
        {
            release.TrySetResult();
            releaseRunning.TrySetResult();
            debugger.BreakpointUpdated -= HoldSet;
        }

        void HoldSet(object? sender, BreakpointUpdatedEventArgs args)
        {
            if (args.UpdateType == BreakpointUpdateType.Set && args.Breakpoint is LineBreakpoint point)
            {
                set.TrySetResult(point);
                release.Task.WaitAsync(token).GetAwaiter().GetResult();
            }
            if (args.UpdateType == BreakpointUpdateType.Removed)
            {
                removed.TrySetResult(args.Breakpoint);
            }
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task ThrowingNativeSetObserverRollsBackTheExactRegisteredPoints(int faultAt)
    {
        const string fault = "Injected owned breakpoint Set observer failure.";
        using var deadline = Deadline();
        var token = deadline.Token;
        using var script = new Script("'entry'\n'one'\n'two'\n");
        await using var owner = new PowerShellSession("owned-set-fault");
        var unrelated = await owner.AddLineBreakpointAsync(script.Path, 1, token);
        var debugger = owner.NativeRunspace.Debugger;
        var points = new List<LineBreakpoint>();
        var removed = new List<Breakpoint>();
        var invocation = Assert.IsType<OwnedDebugInvocation>(owner.PrepareOwnedDebugInvocation(script.Path, script.Text,
            [new(2, Condition: "$true"), new(3, Condition: "$true")]));
        var lease = Acquire(owner, invocation);
        debugger.BreakpointUpdated += InjectSetFailure;
        try
        {
            var result = await FinishAsync(await owner.ExecuteOwnedDebugInvocationAsync(invocation, token), token);
            Assert.Equal(fault, Assert.Single(result.Errors));
            Assert.Empty(result.OutputObjects);
            Assert.Equal(faultAt, points.Count);
            Assert.Equal(points, removed);
            Assert.All(points, point => Assert.Null(debugger.GetBreakpoint(point.Id)));
            Assert.All(points, point => Assert.Null(OwnedBreakpointHitAction.GetRegisteredBinding(point)));
            Assert.Empty(invocation.NativeBreakpoints);
            Assert.Equal(unrelated, Assert.Single(owner.GetBreakpointSnapshot()));
            Assert.Equal(OwnedDebugLeaseEnd.InvocationRetired, await lease.Completion.WaitAsync(token));
        }
        finally
        {
            debugger.BreakpointUpdated -= InjectSetFailure;
        }

        void InjectSetFailure(object? sender, BreakpointUpdatedEventArgs args)
        {
            if (args.UpdateType == BreakpointUpdateType.Set && args.Breakpoint is LineBreakpoint point)
            {
                Assert.Same(point, debugger.GetBreakpoint(point.Id));
                points.Add(point);
                if (points.Count == faultAt)
                {
                    throw new InvalidOperationException(fault);
                }
            }
            if (args.UpdateType == BreakpointUpdateType.Removed)
            {
                removed.Add(args.Breakpoint);
            }
        }
    }

    [Fact]
    public async Task OwnedConditionUsesNativeLocalsAfterTheCountGate()
    {
        using var deadline = Deadline();
        var token = deadline.Token;
        using var script = new Script("""
            $item = 99
            $global:visits = @()
            function Read-Items {
                foreach ($item in 1..5) {
                    $item
                }
            }
            Read-Items
            $global:visits -join ','
            """);
        await using var owner = new PowerShellSession("owned-condition-scope");
        var condition = "$($global:visits += $item; $_ = 'changed'; $item -eq 4)";
        var invitation = Prepare(owner, script, new(5, new(BreakpointHitMode.Multiple, 2), condition));
        var lease = Acquire(owner, invitation);
        var events = await owner.ExecuteOwnedDebugInvocationAsync(invitation, token);
        var entry = await ReadStopAsync(events, token);
        Assert.True(lease.TryResume(entry.StopId, DebugResumeActionKind.Continue));
        var hit = await ReadStopAsync(events, token);
        Assert.True(hit.WasOwnedScriptBreakpoint);
        Assert.Equal((condition, 4), (Assert.Single(hit.Breakpoints).Condition, Assert.Single(hit.Breakpoints).HitCount));
        Assert.Contains(hit.Locals, local => local.Name == "item" && Equals(local.RawValue, 4));
        Assert.True(lease.TryResume(hit.StopId, DebugResumeActionKind.Continue));
        Assert.Equal(new object[] { 1, 2, 3, 4, 5, "2,4" }, (await FinishAsync(events, token)).OutputObjects);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DetachAndConditionAdmissionHaveOneWinner(bool detachFirst)
    {
        using var deadline = Deadline();
        var token = deadline.Token;
        using var gate = new DebuggerPauseTestGate();
        using var script = new Script($"$global:observed = 'none'\n{(detachFirst ? gate.Call : "'before'")}\n'condition target'\n$global:observed\n");
        var attemptRelease = "[PowerShellAnalyzer.PowerShell.PowerShellSession+OwnedBreakpointHitAction]::ReleaseCondition(" +
            "[regex]::Match([runspace]::DefaultRunspace.Debugger.GetBreakpoints()[0].Action.ToString(), 'Private condition guard ([0-9a-f]+)').Groups[1].Value) > $null";
        var condition = $"$($global:observed = 'evaluated'; {(detachFirst ? "" : attemptRelease + "; " + gate.Call + ";")} $false)";
        await using var owner = new PowerShellSession("owned-condition-detach");
        var invitation = Prepare(owner, script, new(3, Condition: condition));
        var lease = Acquire(owner, invitation);
        var events = await owner.ExecuteOwnedDebugInvocationAsync(invitation, token);
        var entry = await ReadStopAsync(events, token);
        Assert.True(lease.TryResume(entry.StopId, DebugResumeActionKind.Continue));
        try
        {
            await gate.Entered.WaitAsync(token);
            if (!detachFirst)
            {
                Assert.False(await lease.TryPauseAsync());
            }
            Assert.Equal(detachFirst, lease.TryDetach(null));
            gate.Release();
            var result = await FinishAsync(events, token);
            Assert.Empty(result.Errors);
            Assert.Equal(detachFirst ? "none" : "evaluated", result.OutputObjects.Last());
            Assert.Equal(detachFirst ? OwnedDebugLeaseEnd.Detached : OwnedDebugLeaseEnd.InvocationRetired,
                await lease.Completion.WaitAsync(token));
        }
        finally
        {
            gate.Release();
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OnlyTheRunningVerifiedOwnerCanArmAPauseAndDetachClearsIt(bool detach)
    {
        using var deadline = Deadline();
        var token = deadline.Token;
        await using var owner = new PowerShellSession("exact-owned-pause");
        OwnedDebugLease? retired = null;
        for (var run = 0; run < 2; run++)
        {
            using var gate = new DebuggerPauseTestGate();
            using var script = new Script($"{gate.Call}\n'after pause'\n");
            var invocation = Prepare(owner, script);
            var lease = Acquire(owner, invocation);
            Assert.False(await lease.TryPauseAsync());
            var events = await owner.ExecuteOwnedDebugInvocationAsync(invocation, token);
            var entry = await ReadStopAsync(events, token);
            Assert.False(await lease.TryPauseAsync());
            Assert.True(lease.TryResume(entry.StopId, DebugResumeActionKind.Continue));
            try
            {
                await gate.Entered.WaitAsync(token);
                if (retired is not null)
                {
                    Assert.False(await retired.TryPauseAsync());
                }
                Assert.False(await owner.RequestDebuggerPauseAsync(token));
                Assert.True(await lease.TryPauseAsync());
                Assert.False(await lease.TryPauseAsync());
                if (detach)
                {
                    Assert.True(lease.TryDetach(null));
                    Assert.False(await lease.TryPauseAsync());
                }
            }
            finally
            {
                gate.Release();
            }

            if (!detach)
            {
                var stopped = await ReadStopAsync(events, token);
                Assert.True(stopped.WasPauseRequested);
                Assert.Equal((script.Path, 2, 1), (stopped.ScriptPath, stopped.Line, stopped.Column));
                Assert.NotEqual(entry.StopId, stopped.StopId);
                Assert.False(await lease.TryPauseAsync());
                Assert.False(lease.TryResume(entry.StopId, DebugResumeActionKind.Continue));
                Assert.True(lease.TryResume(stopped.StopId, DebugResumeActionKind.Continue));
            }

            var summary = await FinishAsync(events, token);
            Assert.Empty(summary.Errors);
            Assert.False(summary.WasStopped);
            Assert.Equal("after pause", Assert.Single(summary.OutputObjects));
            Assert.Equal(detach ? OwnedDebugLeaseEnd.Detached : OwnedDebugLeaseEnd.InvocationRetired, await lease.Completion.WaitAsync(token));
            Assert.False(await lease.TryPauseAsync());
            retired = lease;
        }
    }

    [Theory]
    [InlineData("before")]
    [InlineData("after")]
    [InlineData("public-control")]
    public async Task PrivatePauseDoesNotArmExistingOrNewlyMonitoredRunspaces(string registration)
    {
        using var deadline = Deadline();
        var token = deadline.Token;
        using var parentGate = new DebuggerPauseTestGate();
        using var childGate = new DebuggerPauseTestGate();
        using var parentScript = new Script($"{parentGate.Call}\n'parent ran'\n");
        await using var owner = new PowerShellSession("owned-pause-with-monitored-child");
        using var child = RunspaceFactory.CreateRunspace(InitialSessionState.CreateDefault2());
        child.Open();
        var childStops = 0;
        child.Debugger.DebuggerStop += (_, stop) =>
        {
            Interlocked.Increment(ref childStops);
            stop.ResumeAction = DebuggerResumeAction.Continue;
        };
        using var childPipeline = NativePowerShell.Create();
        childPipeline.Runspace = child;
        childPipeline.AddScript($"{childGate.Call}\n'child ran'\n");
        var childExecution = childPipeline.InvokeAsync();
        var monitor = new PSStandaloneMonitorRunspaceInfo(child);
        var native = owner.NativeRunspace.Debugger;
        try
        {
            var invocation = Prepare(owner, parentScript);
            var lease = Acquire(owner, invocation);
            var events = await owner.ExecuteOwnedDebugInvocationAsync(invocation, token);
            var entry = await ReadStopAsync(events, token);
            Assert.True(lease.TryResume(entry.StopId, DebugResumeActionKind.Continue));
            await Task.WhenAll(parentGate.Entered, childGate.Entered).WaitAsync(token);
            if (registration != "after")
            {
                DebuggerUtils.StartMonitoringRunspace(native, monitor);
            }
            if (registration == "public-control")
            {
                native.SetDebuggerStepMode(true);
            }
            else
            {
                Assert.True(await lease.TryPauseAsync());
            }
            if (registration == "after")
            {
                DebuggerUtils.StartMonitoringRunspace(native, monitor);
            }

            parentGate.Release();
            var stopped = await ReadStopAsync(events, token);
            Assert.Equal((parentScript.Path, 2), (stopped.ScriptPath, stopped.Line));
            Assert.Equal(registration != "public-control", stopped.WasPauseRequested);
            Assert.True(lease.TryDetach(stopped.StopId));
            childGate.Release();
            var childOutput = await childExecution.WaitAsync(token);
            Assert.Equal("child ran", Assert.Single(childOutput).BaseObject);
            Assert.Equal("parent ran", Assert.Single((await FinishAsync(events, token)).OutputObjects));
            Assert.Equal(registration == "public-control", Volatile.Read(ref childStops) > 0);
        }
        finally
        {
            parentGate.Release();
            childGate.Release();
            DebuggerUtils.EndMonitoringRunspace(native, monitor);
        }
    }

    [Fact]
    public async Task PrivatePauseClosingBraceHandoffCannotBeDetachedBeforeTheCallerStop()
    {
        using var deadline = Deadline();
        var token = deadline.Token;
        using var gate = new DebuggerPauseTestGate();
        using var script = new Script($"function Invoke-PsaGatedPause {{\n    {gate.Call}\n}}\nInvoke-PsaGatedPause\n'caller statement'\n");
        await using var owner = new PowerShellSession("owned-pause-skip-closing-brace");
        var invocation = Prepare(owner, script);
        var lease = Acquire(owner, invocation);
        var handoff = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        owner.NativeRunspace.Debugger.DebuggerStop += (_, stop) =>
        {
            if (stop.InvocationInfo.ScriptLineNumber == 3 && stop.ResumeAction == DebuggerResumeAction.StepOut)
            {
                handoff.TrySetResult(lease.TryDetach(null));
            }
        };
        var events = await owner.ExecuteOwnedDebugInvocationAsync(invocation, token);
        var entry = await ReadStopAsync(events, token);
        Assert.True(lease.TryResume(entry.StopId, DebugResumeActionKind.Continue));
        try
        {
            await gate.Entered.WaitAsync(token);
            Assert.True(await lease.TryPauseAsync());
        }
        finally
        {
            gate.Release();
        }

        Assert.False(await handoff.Task.WaitAsync(TimeSpan.FromSeconds(4), token));
        var stopped = await ReadStopAsync(events, token);
        Assert.True(stopped.WasPauseRequested);
        Assert.Equal((script.Path, 5, 1), (stopped.ScriptPath, stopped.Line, stopped.Column));
        Assert.True(lease.TryDetach(stopped.StopId));
        Assert.Equal("caller statement", Assert.Single((await FinishAsync(events, token)).OutputObjects));
    }

    [Theory]
    [InlineData(2, false)]
    [InlineData(3, false)]
    [InlineData(2, true)]
    public async Task ConditionNeverRunsOnSamePathReplacementEvenBeforeTheCountGate(int count, bool detach)
    {
        using var deadline = Deadline();
        var token = deadline.Token;
        using var gate = new DebuggerPauseTestGate();
        using var script = new Script($"'entry'\n    'original target'\n{gate.Call}\n& $PSCommandPath\n'outer tail'\n");
        var marker = Path.Combine(Path.GetDirectoryName(script.Path)!, "evaluated");
        var condition = $"$([IO.File]::WriteAllText('{marker.Replace("'", "''", StringComparison.Ordinal)}', 'unsafe'); $false)";
        await using var owner = new PowerShellSession("owned-stale-condition");
        var invocation = Prepare(owner, script, new(2, new(BreakpointHitMode.Exactly, count), condition));
        var lease = Acquire(owner, invocation);
        var events = await owner.ExecuteOwnedDebugInvocationAsync(invocation, token);
        var entry = await ReadStopAsync(events, token);
        Assert.True(lease.TryResume(entry.StopId, DebugResumeActionKind.Continue));
        try
        {
            await gate.Entered.WaitAsync(token);
            await File.WriteAllTextAsync(script.Path, "'replacement entry'\n    'unverified target'\n", token);
            if (detach)
            {
                Assert.True(lease.TryDetach(null));
            }
            gate.Release();
            var result = await FinishAsync(events, token);
            if (detach)
            {
                Assert.Null(result.DebugSourceError);
                Assert.Equal(new object[] { "entry", "original target", "replacement entry", "unverified target", "outer tail" }, result.OutputObjects);
            }
            else
            {
                Assert.Contains("could not verify the saved-source breakpoint at line 2", result.DebugSourceError);
                Assert.Equal(new object[] { "entry", "original target", "replacement entry" }, result.OutputObjects);
            }
            Assert.False(File.Exists(marker));
        }
        finally
        {
            gate.Release();
        }
    }

    [Fact]
    public async Task OwnerCancellationDuringConditionCannotPublishALateStop()
    {
        using var deadline = Deadline();
        var token = deadline.Token;
        using var cancelOwner = new CancellationTokenSource();
        using var gate = new DebuggerPauseTestGate();
        using var script = new Script("'entry'\n'late target'\n");
        await using var owner = new PowerShellSession("owned-condition-cancel");
        var invocation = Prepare(owner, script, new(2, Condition: $"$({gate.Call}; $true)"));
        var lease = Acquire(owner, invocation);
        var events = await owner.ExecuteOwnedDebugInvocationAsync(invocation, cancelOwner.Token);
        var entry = await ReadStopAsync(events, token);
        Assert.True(lease.TryResume(entry.StopId, DebugResumeActionKind.Continue));
        try
        {
            await gate.Entered.WaitAsync(token);
            await cancelOwner.CancelAsync().WaitAsync(token);
            gate.Release();
            var result = await FinishAsync(events, token);
            Assert.True(result.WasStopped);
            Assert.DoesNotContain("late target", result.OutputObjects);
            Assert.Empty(invocation.NativeBreakpoints);
            Assert.Null(invocation.EvaluatingCondition);
        }
        finally
        {
            gate.Release();
        }
    }

    [Theory]
    [InlineData("ConstrainedLanguage", "$false")]
    [InlineData("ConstrainedLanguage", "$true")]
    [InlineData("ConstrainedLanguage", "throw 'condition failed after changing language mode'")]
    [InlineData("RestrictedLanguage", "$false")]
    [InlineData("NoLanguage", "$false")]
    public async Task LosingTheConditionBridgeMidExpressionFailsClosed(string mode, string ending)
    {
        using var deadline = Deadline();
        var token = deadline.Token;
        using var script = new Script("'entry'\n'unverified target'\n");
        await using var owner = new PowerShellSession("owned-condition-mode-loss");
        var condition = $"$($ExecutionContext.SessionState.LanguageMode = '{mode}'; {ending})";
        var invocation = Prepare(owner, script, new(2, Condition: condition));
        var lease = Acquire(owner, invocation);
        var events = await owner.ExecuteOwnedDebugInvocationAsync(invocation, token);
        var entry = await ReadStopAsync(events, token);
        Assert.True(lease.TryResume(entry.StopId, DebugResumeActionKind.Continue));
        var result = await FinishAsync(events, token);
        Assert.True(result.DebugSourceError?.Contains("could not verify the saved-source breakpoint at line 2", StringComparison.Ordinal) == true,
            $"Output: [{string.Join(", ", result.OutputObjects)}]; errors: [{string.Join(", ", result.Errors)}]");
        Assert.Equal("entry", Assert.Single(result.OutputObjects));
        Assert.Null(invocation.EvaluatingCondition);
    }

    [Theory]
    [InlineData("$?")]
    [InlineData("$(throw 'owned condition failure')")]
    public async Task FalseOrThrowingOwnedConditionDoesNotBecomeAnUnconditionalStop(string condition)
    {
        using var deadline = Deadline();
        var token = deadline.Token;
        using var gate = new DebuggerPauseTestGate();
        using var script = new Script($"Write-Error 'expected failure' -ErrorAction SilentlyContinue\n$?\n{gate.Call}\n'continued'\n");
        await using var owner = new PowerShellSession("owned-condition-status");
        var invocation = Prepare(owner, script, new(2, Condition: condition));
        var lease = Acquire(owner, invocation);
        var events = await owner.ExecuteOwnedDebugInvocationAsync(invocation, token);
        var entry = await ReadStopAsync(events, token);
        Assert.True(lease.TryResume(entry.StopId, DebugResumeActionKind.Continue));
        try
        {
            await gate.Entered.WaitAsync(token);
            Assert.Null(invocation.EvaluatingCondition);
            Assert.True(lease.TryDetach(null));
        }
        finally
        {
            gate.Release();
        }
        var result = await FinishAsync(events, token);
        Assert.Null(result.DebugSourceError);
        if (condition == "$?")
        {
            Assert.Equal(new object[] { false, "continued" }, result.OutputObjects);
        }
        else
        {
            Assert.Equal("continued", result.OutputObjects.Last());
        }
        Assert.Null(invocation.EvaluatingCondition);
    }

    [Theory]
    [InlineData("$true; $false")]
    [InlineData("$(break)")]
    [InlineData("using module ./DoNotLoad.psm1\n$true")]
    public async Task UnsupportedConditionPreventsBindingAndScriptExecution(string condition)
    {
        using var deadline = Deadline();
        var token = deadline.Token;
        using var script = new Script("'entry'\n'condition target'\n");
        await using var owner = new PowerShellSession("owned-condition-validation");
        var invocation = Assert.IsType<OwnedDebugInvocation>(owner.PrepareOwnedDebugInvocation(script.Path, script.Text,
            [new(1), new(2, Condition: condition)]));
        Acquire(owner, invocation);
        var result = await FinishAsync(await owner.ExecuteOwnedDebugInvocationAsync(invocation, token), token);
        Assert.Contains("needs a single expression", result.DebugSourceError);
        Assert.Empty(result.OutputObjects);
        Assert.Empty(owner.GetBreakpointSnapshot());
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task CleanupAttemptsEveryNativeRemovalWhenTheUpdatedSubscriberThrows(int faultCount)
    {
        using var deadline = Deadline();
        var token = deadline.Token;
        using var script = new Script("'entry'\n'one'\n'two'\n'last'\n");
        await using var owner = new PowerShellSession("owned-cleanup-fault");
        var hitRule = new BreakpointHitFilter(BreakpointHitMode.Exactly, 2);
        var invocation = Assert.IsType<OwnedDebugInvocation>(owner.PrepareOwnedDebugInvocation(script.Path, script.Text,
            [new(2, hitRule), new(3, hitRule), new(4, hitRule)]));
        var lease = Acquire(owner, invocation);
        var events = await owner.ExecuteOwnedDebugInvocationAsync(invocation, token);
        var entry = await ReadStopAsync(events, token);
        var points = invocation.NativeBreakpoints.Select(binding => binding.Point).ToArray();
        Assert.Equal(3, points.Length);
        Assert.All(points, point => Assert.Same(invocation, OwnedBreakpointHitAction.GetRegisteredBinding(point)?.Invocation));

        var debugger = owner.NativeRunspace.Debugger;
        var attempts = new List<int>();
        debugger.BreakpointUpdated += ThrowOnRemoval;
        try
        {
            Assert.True(lease.TryResume(entry.StopId, DebugResumeActionKind.Continue));
            var completed = new List<SessionEvent>();
            await foreach (var item in events.ReadAllAsync(token))
            {
                Assert.IsNotType<DebuggerStoppedEvent>(item);
                completed.Add(item);
            }

            Assert.Equal(points.Select(point => point.Id), attempts);
            Assert.All(points, point => Assert.Null(debugger.GetBreakpoint(point.Id)));
            Assert.All(points, point => Assert.Null(OwnedBreakpointHitAction.GetRegisteredBinding(point)));
            Assert.Empty(invocation.NativeBreakpoints);
            Assert.Empty(owner.GetBreakpointSnapshot());
            Assert.Equal(OwnedDebugLeaseEnd.InvocationRetired, await lease.Completion.WaitAsync(token));

            var removals = completed.OfType<BreakpointChangedEvent>().Where(item => item.IsRemoved)
                .Select(item => Assert.IsType<BreakpointInfo>(item.Breakpoint)).ToArray();
            Assert.Equal(attempts, removals.Select(point => point.Id));
            Assert.All(removals, point => Assert.Equal(hitRule, point.HitFilter));

            var result = Assert.Single(completed.OfType<ExecutionCompletedEvent>()).Summary;
            Assert.False(result.WasStopped);
            Assert.Equal(new object[] { "entry", "one", "two", "last" }, result.OutputObjects);
            var diagnostic = Assert.Single(result.Errors);
            Assert.Equal(diagnostic, Assert.Single(completed.OfType<ErrorReceivedEvent>()).Text);
            if (faultCount == 1)
            {
                Assert.Equal(FaultMessage(points[0].Id), diagnostic);
            }
            foreach (var faulted in points.Take(faultCount))
            {
                Assert.Contains(FaultMessage(faulted.Id), diagnostic, StringComparison.Ordinal);
            }
        }
        finally
        {
            debugger.BreakpointUpdated -= ThrowOnRemoval;
        }

        var next = await FinishAsync(await owner.ExecuteAsync(new ExecutionRequest("'next'"), token), token);
        Assert.Empty(next.Errors);
        Assert.Equal("next", Assert.Single(next.OutputObjects));

        void ThrowOnRemoval(object? sender, BreakpointUpdatedEventArgs updated)
        {
            if (updated.UpdateType == BreakpointUpdateType.Removed)
            {
                attempts.Add(updated.Breakpoint.Id);
                if (attempts.Count <= faultCount)
                {
                    throw new InvalidOperationException(FaultMessage(updated.Breakpoint.Id));
                }
            }
        }

        static string FaultMessage(int id) => $"Injected removal observer fault for breakpoint {id}.";
    }

    [Theory]
    [InlineData(BreakpointHitMode.Exactly, new[] { 2 })]
    [InlineData(BreakpointHitMode.AtLeast, new[] { 2, 3, 4, 5 })]
    [InlineData(BreakpointHitMode.Multiple, new[] { 2, 4 })]
    public async Task OwnedHitRulesStartFreshEachLaunchAndNeverChangeTheWorkbench(BreakpointHitMode mode, int[] expectedHits)
    {
        using var deadline = Deadline();
        var token = deadline.Token;
        using var script = new Script("foreach ($item in 1..5) {\n    $item\n}\n");
        var filter = new BreakpointHitFilter(mode, 2);
        await using var workbench = new PowerShellSession("hit-rule-workbench");
        var point = await workbench.AddLineBreakpointAsync(script.Path, 2, token);
        Assert.True(await workbench.SetLineBreakpointPolicyAsync(point.Id, null, filter, token));
        var ordinaryEvents = await workbench.ExecuteAsync(new ExecutionRequest($"& '{script.Path.Replace("'", "''")}'"), token);
        await foreach (var item in ordinaryEvents.ReadAllAsync(token))
        {
            if (item is DebuggerStoppedEvent stopped)
            {
                Assert.True(await workbench.TryResumeDebuggerAsync(DebugResumeActionKind.Continue, stopped.StopInfo.StopId, token));
            }
        }
        var original = Assert.Single(workbench.GetBreakpointSnapshot());
        var nativeOriginal = workbench.NativeRunspace.Debugger.GetBreakpoint(original.Id);
        Assert.Equal(5, original.HitCount);

        await using var owner = new PowerShellSession("private-hit-rule");
        var previousId = original.Id;
        for (var launch = 0; launch < 2; launch++)
        {
            var invocation = Prepare(owner, script, new(2, filter));
            var lease = Acquire(owner, invocation);
            var events = await owner.ExecuteOwnedDebugInvocationAsync(invocation, token);
            var entry = await ReadStopAsync(events, token);
            Assert.Empty(entry.Breakpoints);
            var initial = Assert.Single(owner.GetBreakpointSnapshot());
            Assert.Equal(0, initial.HitCount);
            Assert.Equal(filter, initial.HitFilter);
            Assert.NotEqual(previousId, initial.Id);
            previousId = initial.Id;
            Assert.True(lease.TryResume(entry.StopId, DebugResumeActionKind.Continue));
            foreach (var count in expectedHits)
            {
                var hit = await ReadStopAsync(events, token);
                Assert.True(hit.WasOwnedScriptBreakpoint);
                Assert.Equal((script.Path, 2, 5), (hit.ScriptPath, hit.Line, hit.Column));
                var bound = Assert.Single(hit.Breakpoints);
                Assert.Equal((initial.Id, count, filter, false), (bound.Id, bound.HitCount, bound.HitFilter, bound.HasCustomAction));
                Assert.Contains(hit.Locals, local => local.Name == "item" && Equals(local.RawValue, count));
                Assert.True(lease.TryResume(hit.StopId, DebugResumeActionKind.Continue));
            }
            var result = await FinishAsync(events, token);
            Assert.Empty(result.Errors);
            Assert.Equal(new[] { 1, 2, 3, 4, 5 }, result.OutputObjects.Select(value =>
                Assert.IsType<int>(value is PSObject wrapper ? wrapper.BaseObject : value)));
            Assert.Empty(owner.GetBreakpointSnapshot());
        }

        Assert.Equal(original, Assert.Single(workbench.GetBreakpointSnapshot()));
        Assert.Same(nativeOriginal, workbench.NativeRunspace.Debugger.GetBreakpoint(original.Id));
    }

    [Fact]
    public async Task SteppingOntoAHitRuleDoesNotConsumeAnActionDispatch()
    {
        using var deadline = Deadline();
        var token = deadline.Token;
        using var script = new Script("foreach ($item in 1..3) {\n    $item\n}\n");
        await using var owner = new PowerShellSession("private-hit-rule-step");
        var invocation = Prepare(owner, script, new(2, new(BreakpointHitMode.Exactly, 1)));
        var lease = Acquire(owner, invocation);
        var events = await owner.ExecuteOwnedDebugInvocationAsync(invocation, token);
        var step = await ReadStopAsync(events, token);
        for (var attempts = 0; attempts < 4 && step.Line != 2; attempts++)
        {
            Assert.True(lease.TryResume(step.StopId, DebugResumeActionKind.StepInto));
            step = await ReadStopAsync(events, token);
        }
        Assert.Equal(2, step.Line);
        Assert.False(step.WasOwnedScriptBreakpoint);
        Assert.Empty(step.Breakpoints);
        Assert.Equal(0, Assert.Single(owner.GetBreakpointSnapshot()).HitCount);
        Assert.True(lease.TryResume(step.StopId, DebugResumeActionKind.Continue));
        var hit = await ReadStopAsync(events, token);
        Assert.True(hit.WasOwnedScriptBreakpoint);
        Assert.Equal(1, Assert.Single(hit.Breakpoints).HitCount);
        Assert.True(lease.TryResume(hit.StopId, DebugResumeActionKind.Continue));
        Assert.Empty((await FinishAsync(events, token)).Errors);
    }

    [Fact]
    public async Task HitRuleWithoutAccessToTheGuardDoesNotBecomeAnUnconditionalStop()
    {
        using var deadline = Deadline();
        var token = deadline.Token;
        using var script = new Script("'entry'\n$ExecutionContext.SessionState.LanguageMode = 'ConstrainedLanguage'\n'unverified target'\n");
        await using var owner = new PowerShellSession("private-hit-rule-limited-language");
        var invocation = Prepare(owner, script, new(3, new(BreakpointHitMode.Exactly, 1)));
        var lease = Acquire(owner, invocation);
        var events = await owner.ExecuteOwnedDebugInvocationAsync(invocation, token);
        var entry = await ReadStopAsync(events, token);
        Assert.True(lease.TryResume(entry.StopId, DebugResumeActionKind.Continue));
        var result = await FinishAsync(events, token);
        Assert.Contains("could not verify the saved-source breakpoint at line 3", result.DebugSourceError);
        Assert.True(result.WasStopped);
        Assert.Equal("entry", Assert.Single(result.OutputObjects));
    }

    [Fact]
    public async Task AFilteredOutHitDoesNotOverwriteTheScriptsLastCommandStatus()
    {
        using var deadline = Deadline();
        var token = deadline.Token;
        using var script = new Script("Write-Error 'expected failure' -ErrorAction SilentlyContinue\n$?\n");
        await using var owner = new PowerShellSession("private-hit-rule-status");
        var invocation = Prepare(owner, script, new(2, new(BreakpointHitMode.AtLeast, 2)));
        var lease = Acquire(owner, invocation);
        var events = await owner.ExecuteOwnedDebugInvocationAsync(invocation, token);
        var entry = await ReadStopAsync(events, token);
        Assert.True(lease.TryResume(entry.StopId, DebugResumeActionKind.Continue));
        var result = await FinishAsync(events, token);
        Assert.Null(result.DebugSourceError);
        Assert.False(Assert.IsType<bool>(Assert.Single(result.OutputObjects)));
    }

    [Theory]
    [InlineData(BreakpointHitMode.Exactly, false)]
    [InlineData(BreakpointHitMode.AtLeast, false)]
    [InlineData(BreakpointHitMode.Multiple, false)]
    [InlineData(BreakpointHitMode.Exactly, true)]
    public async Task ReplacementMustBeVerifiedOnANonqualifyingHitUnlessDetachWon(BreakpointHitMode mode, bool detach)
    {
        using var deadline = Deadline();
        var token = deadline.Token;
        using var gate = new DebuggerPauseTestGate();
        using var script = new Script($"'entry'\n    'original target'\n{gate.Call}\n& $PSCommandPath\n'outer tail'\n");
        await using var owner = new PowerShellSession("private-hit-rule-replacement");
        var invocation = Prepare(owner, script, new(2, new(mode, 3)));
        var lease = Acquire(owner, invocation);
        var events = await owner.ExecuteOwnedDebugInvocationAsync(invocation, token);
        var entry = await ReadStopAsync(events, token);
        var id = Assert.Single(owner.GetBreakpointSnapshot()).Id;
        Assert.True(lease.TryResume(entry.StopId, DebugResumeActionKind.Continue));
        try
        {
            await gate.Entered.WaitAsync(token);
            var native = owner.NativeRunspace.Debugger.GetBreakpoint(id);
            Assert.Equal(1, native.HitCount);
            var laterNativeStops = 0;
            owner.NativeRunspace.Debugger.DebuggerStop += (_, args) =>
            {
                if (args.Breakpoints.Any(point => ReferenceEquals(point, native)))
                {
                    Interlocked.Increment(ref laterNativeStops);
                }
            };
            await File.WriteAllTextAsync(script.Path, "'replacement entry'\n    'replacement target'\n", token);
            if (detach)
            {
                Assert.True(lease.TryDetach(null));
                Assert.Equal(OwnedDebugLeaseEnd.Detached, await lease.Completion.WaitAsync(token));
            }
            gate.Release();

            var result = await FinishAsync(events, token);
            Assert.Equal(2, native.HitCount); // The SDK incremented, even when the lease was retired.
            if (detach)
            {
                Assert.Equal(0, Volatile.Read(ref laterNativeStops));
                Assert.Null(result.DebugSourceError);
                Assert.False(result.WasStopped);
                Assert.Equal(new object[] { "entry", "original target", "replacement entry", "replacement target", "outer tail" },
                    result.OutputObjects);
            }
            else
            {
                Assert.Equal(1, Volatile.Read(ref laterNativeStops));
                Assert.Contains("could not verify the saved-source breakpoint at line 2", result.DebugSourceError);
                Assert.True(result.WasStopped);
                Assert.Equal(new object[] { "entry", "original target", "replacement entry" }, result.OutputObjects);
            }
        }
        finally
        {
            gate.Release();
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ImportedBreakpointRequiresLiveSourceAndNeverParksAfterDetach(bool reenterReplacement)
    {
        using var deadline = Deadline();
        var token = deadline.Token;
        using var script = new Script(reenterReplacement
            ? "'entry'\n    'original breakpoint'\n& $PSCommandPath\n'outer tail'\n"
            : "'entry'\n    'original breakpoint'\n'outer tail'\n");
        await using var workbench = new PowerShellSession("origin");
        var original = await workbench.AddLineBreakpointAsync(script.Path, 2, token);
        await using var owner = new PowerShellSession("private-breakpoints");
        var invitation = Assert.IsType<OwnedDebugInvocation>(owner.PrepareOwnedDebugInvocation(script.Path, script.Text,
            reenterReplacement ? [new(2)] : [new(2), new(3)]));
        var lease = Acquire(owner, invitation);
        var events = await owner.ExecuteOwnedDebugInvocationAsync(invitation, token);
        var entry = await ReadStopAsync(events, token);
        Assert.Equal(1, entry.Line);
        Assert.False(entry.WasOwnedScriptBreakpoint);
        Assert.True(lease.TryResume(entry.StopId, DebugResumeActionKind.Continue));
        var next = await ReadStopAsync(events, token);
        Assert.Equal((script.Path, 2, 5), (next.ScriptPath, next.Line, next.Column));
        Assert.True(next.WasOwnedScriptBreakpoint);
        var hit = Assert.Single(next.Breakpoints);
        Assert.NotEqual(original.Id, hit.Id);
        Assert.Equal(1, hit.HitCount);
        Assert.False(lease.TryDetach(entry.StopId));

        if (reenterReplacement)
        {
            await File.WriteAllTextAsync(script.Path, "'replacement entry'\n    'never execute replacement breakpoint'\n", token);
            Assert.True(lease.TryResume(next.StopId, DebugResumeActionKind.Continue));
            var failed = await FinishAsync(events, token);
            Assert.Contains("could not verify the saved-source breakpoint at line 2", failed.DebugSourceError);
            Assert.Equal(new object[] { "entry", "original breakpoint", "replacement entry" }, failed.OutputObjects);
        }
        else
        {
            Assert.True(lease.TryDetach(next.StopId));
            var detached = await FinishAsync(events, token);
            Assert.Null(detached.DebugSourceError);
            Assert.False(detached.WasStopped);
            Assert.Equal(new object[] { "entry", "original breakpoint", "outer tail" }, detached.OutputObjects);
        }

        Assert.Empty(owner.GetBreakpointSnapshot());
        Assert.Equal(original, Assert.Single(workbench.GetBreakpointSnapshot()));
    }

    private static async Task<DebugStopInfo> ReadStopAsync(ChannelReader<SessionEvent> events, CancellationToken token,
        bool noTraceHits = false)
    {
        await foreach (var item in events.ReadAllAsync(token))
        {
            if (item is DebuggerStoppedEvent stopped)
            {
                return stopped.StopInfo;
            }
            if (noTraceHits)
            {
                Assert.IsNotType<TracepointHitEvent>(item);
            }
            Assert.IsNotType<ExecutionCompletedEvent>(item);
        }
        throw new InvalidOperationException("The invocation ended without pausing.");
    }

    [Fact]
    public async Task OnePreparedLeaseOwnsExactStopsAndUsesTheExistingLiveEventStream()
    {
        using var deadline = Deadline();
        var token = deadline.Token;
        using var gate = new DebuggerPauseTestGate();
        using var script = new Script($"$value = 41\n'live output'\n$Host.UI.WriteLine('leased host')\n{gate.Call}\n$value++\n$value\n");
        await using var owner = new PowerShellSession("owned-stream");
        await using var other = new PowerShellSession("unrelated");
        var invitation = Prepare(owner, script);
        var identity = invitation.Identity;
        Assert.Equal(Environment.ProcessId, identity.ProcessId);
        Assert.Equal(owner.ActiveLocalRunspaceId, identity.RunspaceId);
        Assert.Null(owner.TryAcquireOwnedDebugLease(invitation, identity with { ProcessId = -1 }));
        Assert.Null(owner.TryAcquireOwnedDebugLease(invitation, identity with { RunspaceId = Guid.NewGuid() }));
        Assert.Null(owner.TryAcquireOwnedDebugLease(invitation, identity with { InvocationId = Guid.NewGuid() }));
        Assert.Null(other.TryAcquireOwnedDebugLease(invitation, identity));
        var copy = new OwnedDebugInvocation(owner, identity, invitation.Request);
        Assert.Null(owner.TryAcquireOwnedDebugLease(copy, identity));
        await Assert.ThrowsAsync<InvalidOperationException>(() => owner.ExecuteOwnedDebugInvocationAsync(invitation, token));
        var claims = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() => owner.TryAcquireOwnedDebugLease(invitation, identity))));
        var lease = Assert.Single(claims.OfType<OwnedDebugLease>());
        await Assert.ThrowsAsync<InvalidOperationException>(() => other.ExecuteOwnedDebugInvocationAsync(invitation, token));

        try
        {
            var events = await owner.ExecuteOwnedDebugInvocationAsync(invitation, token);
            Assert.IsType<ExecutionStartedEvent>(await events.ReadAsync(token));
            var first = Assert.IsType<DebuggerStoppedEvent>(await events.ReadAsync(token)).StopInfo;
            Assert.Equal((script.Path, 1, false), (first.ScriptPath, first.Line, first.IsAttachedRunspace));
            Assert.DoesNotContain(first.Locals, local => local is { Name: "value", DisplayValue: "41" });
            Assert.Empty(first.Breakpoints);
            Assert.False(await owner.TryResumeDebuggerAsync(DebugResumeActionKind.Stop, first.StopId, token));
            Assert.False(await owner.TryExecuteDebuggerCommandAsync(new(Guid.NewGuid(), first.StopId,
                first.ActiveFrameIndex, "throw 'not the lease'"), token));
            Assert.False(await owner.RequestDebuggerPauseAsync(token));
            await Assert.ThrowsAsync<InvalidOperationException>(() => owner.ExecuteOwnedDebugInvocationAsync(invitation, token));
            Assert.True(lease.TryResume(first.StopId, DebugResumeActionKind.StepOver));
            Assert.Equal(DebugResumeActionKind.StepOver, Assert.IsType<DebuggerResumedEvent>(await events.ReadAsync(token)).Action);
            var second = Assert.IsType<DebuggerStoppedEvent>(await events.ReadAsync(token)).StopInfo;
            Assert.Equal(2, second.Line);
            Assert.NotEqual(first.StopId, second.StopId);
            Assert.False(lease.TryResume(first.StopId, DebugResumeActionKind.Stop));
            Assert.False(lease.TryDetach(first.StopId));
            Assert.True(lease.TryResume(second.StopId, DebugResumeActionKind.Continue));

            await gate.Entered.WaitAsync(token);
            Assert.Equal(DebugResumeActionKind.Continue, Assert.IsType<DebuggerResumedEvent>(await events.ReadAsync(token)).Action);
            var live = new List<SessionEvent>();
            using var liveDeadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            liveDeadline.CancelAfter(TimeSpan.FromSeconds(5));
            try
            {
                while (!live.OfType<OutputReceivedEvent>().Any() ||
                    !live.OfType<ConsoleTextReceivedEvent>().Any(e => e.Text.Contains("leased host", StringComparison.Ordinal)))
                {
                    var item = await events.ReadAsync(liveDeadline.Token);
                    Assert.IsNotType<ExecutionCompletedEvent>(item);
                    live.Add(item);
                }
            }
            catch (OperationCanceledException exception)
            {
                throw new InvalidOperationException($"Expected live host and output events; received {string.Join("; ", live)}", exception);
            }
            Assert.Equal("live output", Assert.Single(live.OfType<OutputReceivedEvent>()).Value);
            Assert.False(lease.Completion.IsCompleted);
            gate.Release();
            var summary = await FinishAsync(events, token);
            Assert.Equal(new object[] { "live output", 42 }, summary.OutputObjects);
            Assert.False(summary.WasStopped);
            Assert.Empty(summary.Errors);
            Assert.Equal(OwnedDebugLeaseEnd.InvocationRetired, await lease.Completion.WaitAsync(token));
            Assert.False(lease.TryResume(second.StopId, DebugResumeActionKind.Continue));
            Assert.Null(owner.TryAcquireOwnedDebugLease(invitation, identity));

            var nextInvocation = Prepare(owner, script);
            Assert.Equal(identity.RunspaceId, nextInvocation.Identity.RunspaceId);
            Assert.NotEqual(identity.InvocationId, nextInvocation.Identity.InvocationId);
            var nextLease = Acquire(owner, nextInvocation);
            var nextEvents = await owner.ExecuteOwnedDebugInvocationAsync(nextInvocation, token);
            var nextStop = await ReadEntryAsync(nextEvents, token);
            Assert.False(lease.TryResume(nextStop.StopId, DebugResumeActionKind.Stop));
            Assert.False(lease.TryDetach(nextStop.StopId));
            Assert.True(nextLease.TryResume(nextStop.StopId, DebugResumeActionKind.Stop));
            Assert.True((await FinishAsync(nextEvents, token)).WasStopped);
        }
        finally
        {
            gate.Release();
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DetachOnlyReleasesTheLeaseAndNeverCancelsItsInvocation(bool paused)
    {
        using var deadline = Deadline();
        var token = deadline.Token;
        using var gate = new DebuggerPauseTestGate();
        using var script = new Script($"{gate.Call}\n'after detach'\n");
        await using var owner = new PowerShellSession("owned-detach");
        var breakpoint = await owner.AddLineBreakpointAsync(script.Path, 2, token);
        var invitation = Prepare(owner, script);
        var lease = Acquire(owner, invitation);
        try
        {
            var events = await owner.ExecuteOwnedDebugInvocationAsync(invitation, token);
            var stop = await ReadEntryAsync(events, token);
            Assert.False(lease.TryDetach(null));
            Assert.False(lease.TryDetach(stop.StopId + 1));
            if (paused)
            {
                Assert.True(lease.TryDetach(stop.StopId));
            }
            else
            {
                Assert.True(lease.TryResume(stop.StopId, DebugResumeActionKind.Continue));
                await gate.Entered.WaitAsync(token);
                Assert.False(lease.TryDetach(stop.StopId));
                Assert.True(lease.TryDetach(null));
            }

            Assert.Equal(OwnedDebugLeaseEnd.Detached, await lease.Completion.WaitAsync(token));
            Assert.False(lease.TryResume(stop.StopId, DebugResumeActionKind.Stop));
            Assert.False(lease.TryDetach(null));
            await gate.Entered.WaitAsync(token);
            Assert.Equal(DebugResumeActionKind.Continue, Assert.IsType<DebuggerResumedEvent>(await events.ReadAsync(token)).Action);
            gate.Release();
            var summary = await FinishAsync(events, token);
            Assert.Equal("after detach", Assert.Single(summary.OutputObjects));
            Assert.False(summary.WasStopped);
            var normal = Assert.Single(owner.GetBreakpointSnapshot());
            Assert.Equal(breakpoint.Id, normal.Id);
            Assert.Equal(1, normal.HitCount);
        }
        finally
        {
            gate.Release();
        }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task DetachDuringNativeSnapshotConstructionPreventsStopPublication(bool importedHitRule, bool condition)
    {
        using var deadline = Deadline();
        var token = deadline.Token;
        using var gate = new DebuggerPauseTestGate();
        using var script = new Script("$global:psaOwnedSnapshotArmed = $true\n'after the private callback'\n");
        await using var owner = new PowerShellSession("owned-publication-race");
        var setup = await owner.ExecuteAsync(new ExecutionRequest($$"""
            $PSDefaultParameterValues['Get-Variable:Include'] = {
                if ($global:psaOwnedSnapshotArmed) { {{gate.Call}} }
                '*'
            }
            """), token);
        Assert.Empty((await FinishAsync(setup, token)).Errors);
        if (!importedHitRule)
        {
            await owner.AddLineBreakpointAsync(script.Path, 2, token);
        }
        var invitation = importedHitRule
            ? Prepare(owner, script, new(2, new(BreakpointHitMode.Exactly, 1), condition ? "$true" : null)) : Prepare(owner, script);
        var lease = Acquire(owner, invitation);
        try
        {
            var events = await owner.ExecuteOwnedDebugInvocationAsync(invitation, token);
            var first = await ReadStopAsync(events, token);
            Assert.True(lease.TryResume(first.StopId, DebugResumeActionKind.Continue));
            Assert.IsType<DebuggerResumedEvent>(await events.ReadAsync(token));
            await gate.Entered.WaitAsync(token);
            // The SDK is stopped, but the session has not granted the callback a StopId.
            Assert.True(owner.NativeRunspace.Debugger.InBreakpoint);
            Assert.Null(invitation.EvaluatingCondition);
            Assert.True(lease.TryDetach(null));
            gate.Release();
            var summary = await FinishAsync(events, token);
            Assert.Equal("after the private callback", Assert.Single(summary.OutputObjects));
            Assert.False(summary.WasStopped);
            Assert.Equal(OwnedDebugLeaseEnd.Detached, await lease.Completion.WaitAsync(token));
        }
        finally
        {
            gate.Release();
        }
    }

    [Fact]
    public async Task OwnerCancellationAtEntryDoesNotRunTheStatementOrCancelQueuedExecution()
    {
        using var deadline = Deadline();
        var token = deadline.Token;
        using var cancellation = new CancellationTokenSource();
        using var script = new Script("[IO.File]::WriteAllText((Join-Path $PSScriptRoot 'executed'), 'yes')\n'unreachable'\n");
        var marker = Path.Combine(Path.GetDirectoryName(script.Path)!, "executed");
        await using var owner = new PowerShellSession("owned-cancel");
        var invitation = Prepare(owner, script);
        var lease = Acquire(owner, invitation);
        var events = await owner.ExecuteOwnedDebugInvocationAsync(invitation, cancellation.Token);
        var stop = await ReadEntryAsync(events, token);
        Assert.Equal((script.Path, 1), (stop.ScriptPath, stop.Line));
        Assert.False(File.Exists(marker));
        var next = owner.ExecuteAsync(new ExecutionRequest("'queued ordinary invocation'"), token);
        await cancellation.CancelAsync();
        Assert.Equal(DebugResumeActionKind.Stop, Assert.IsType<DebuggerResumedEvent>(await events.ReadAsync(token)).Action);
        var canceled = await FinishAsync(events, token);
        Assert.True(canceled.WasStopped);
        Assert.Empty(canceled.OutputObjects);
        Assert.False(File.Exists(marker));
        Assert.Equal(OwnedDebugLeaseEnd.InvocationRetired, await lease.Completion.WaitAsync(token));
        Assert.False(lease.TryDetach(stop.StopId));
        Assert.Equal("queued ordinary invocation", Assert.Single((await FinishAsync(await next, token)).OutputObjects));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RunningStopOwnsOnlyTheVerifiedInvocationAndDisarmsPendingPause(bool pauseFirst)
    {
        using var deadline = Deadline();
        var token = deadline.Token;
        using var gate = new DebuggerPauseTestGate();
        using var script = new Script($"{gate.Call}\n'private tail must not execute'\n");
        await using var owner = new PowerShellSession("owned-running-stop");
        var invocation = Prepare(owner, script);
        var lease = Acquire(owner, invocation);
        Assert.False(await lease.TryStopRunningAsync());
        var events = await owner.ExecuteOwnedDebugInvocationAsync(invocation, token);
        var entry = await ReadEntryAsync(events, token);
        Assert.False(await lease.TryStopRunningAsync());
        Assert.True(lease.TryResume(entry.StopId, DebugResumeActionKind.Continue));
        Task<ChannelReader<SessionEvent>> queued;
        try
        {
            await gate.Entered.WaitAsync(token);
            if (pauseFirst)
            {
                Assert.True(await lease.TryPauseAsync());
            }
            queued = owner.ExecuteAsync(new ExecutionRequest("'queued separately'"), token);
            Assert.False(lease.TryResume(entry.StopId, DebugResumeActionKind.Stop));
            Assert.True(await lease.TryStopRunningAsync().WaitAsync(token));
            Assert.False(await lease.TryStopRunningAsync());
            Assert.False(lease.TryDetach(null));
        }
        finally
        {
            gate.Release();
        }

        var summary = await FinishAsync(events, token);
        Assert.True(summary.WasStopped);
        Assert.Empty(summary.OutputObjects);
        Assert.Empty(summary.Errors);
        Assert.Equal(OwnedDebugLeaseEnd.InvocationRetired, await lease.Completion.WaitAsync(token));
        Assert.False(await lease.TryStopRunningAsync());
        var next = await FinishAsync(await queued, token);
        Assert.False(next.WasStopped);
        Assert.Equal("queued separately", Assert.Single(next.OutputObjects));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RunningStopCanWinItsLateBreakpointButNeverCancelAnAlreadyDetachedScript(bool detach)
    {
        using var deadline = Deadline();
        var token = deadline.Token;
        using var script = new Script("$value = 'owned'\n'value after breakpoint'\n");
        await using var owner = new PowerShellSession("owned-running-stop-late-callback");
        var invocation = Prepare(owner, script, new OwnedScriptBreakpoint(2));
        var lease = Acquire(owner, invocation);
        var events = await owner.ExecuteOwnedDebugInvocationAsync(invocation, token);
        var entry = await ReadStopAsync(events, token);
        Assert.Equal(1, entry.Line);
        Assert.True(lease.TryResume(entry.StopId, DebugResumeActionKind.Continue));
        var late = await ReadStopAsync(events, token);
        Assert.Equal(2, late.Line);
        Assert.NotEqual(entry.StopId, late.StopId);

        if (detach)
        {
            Assert.True(lease.TryDetach(late.StopId));
        }
        Assert.Equal(!detach, await lease.TryStopRunningAsync().WaitAsync(token));
        var summary = await FinishAsync(events, token);
        Assert.Equal(!detach, summary.WasStopped);
        Assert.Empty(summary.Errors);
        if (detach)
        {
            Assert.Equal("value after breakpoint", Assert.Single(summary.OutputObjects));
        }
        else
        {
            Assert.Empty(summary.OutputObjects);
        }
    }

    [Fact]
    public async Task ExactStopAndDetachCannotBothWinTheSameNativeStop()
    {
        using var deadline = Deadline();
        var token = deadline.Token;
        using var script = new Script("'tail'\n");
        await using var owner = new PowerShellSession("owned-stop-or-detach");
        var invitation = Prepare(owner, script);
        var lease = Acquire(owner, invitation);
        var events = await owner.ExecuteOwnedDebugInvocationAsync(invitation, token);
        var stop = await ReadEntryAsync(events, token);
        var decisions = await Task.WhenAll(Task.Run(() => lease.TryResume(stop.StopId, DebugResumeActionKind.Stop)),
            Task.Run(() => lease.TryDetach(stop.StopId)));
        Assert.Single(decisions, static won => won);
        Assert.False(lease.TryDetach(null));
        var resumed = Assert.IsType<DebuggerResumedEvent>(await events.ReadAsync(token));
        Assert.Equal(decisions[0] ? DebugResumeActionKind.Stop : DebugResumeActionKind.Continue, resumed.Action);
        var summary = await FinishAsync(events, token);
        Assert.Equal(decisions[0], summary.WasStopped);
        if (decisions[0])
        {
            Assert.Empty(summary.OutputObjects);
        }
        else
        {
            Assert.Equal("tail", Assert.Single(summary.OutputObjects));
        }
        Assert.Equal(decisions[0] ? OwnedDebugLeaseEnd.InvocationRetired : OwnedDebugLeaseEnd.Detached,
            await lease.Completion.WaitAsync(token));
    }

    [Fact]
    public async Task PreCanceledOwnerConsumesOnlyItsOwnReservationWithoutStarting()
    {
        using var deadline = Deadline();
        var token = deadline.Token;
        using var script = new Script("throw 'never started'\n");
        await using var owner = new PowerShellSession("owned-pre-canceled");
        var invitation = Prepare(owner, script);
        var lease = Acquire(owner, invitation);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => owner.ExecuteOwnedDebugInvocationAsync(invitation, new CancellationToken(true)));
        Assert.Equal(OwnedDebugLeaseEnd.InvocationRetired, await lease.Completion.WaitAsync(token));
        Assert.Null(owner.TryAcquireOwnedDebugLease(invitation, invitation.Identity));
        Assert.Equal("ordinary", Assert.Single((await FinishAsync(await owner.ExecuteAsync(new ExecutionRequest("'ordinary'"), token), token)).OutputObjects));
    }

    [Fact]
    public async Task ForwardedChildStopCannotBecomeOwnedAndCancellationOnlyStopsTheController()
    {
        using var deadline = Deadline();
        var token = deadline.Token;
        using var cancellation = new CancellationTokenSource();
        using var child = new AttachedRunspaceFixture();
        using var script = new Script(child.AttachCommand + "\n'controller tail'\n");
        await using var owner = new PowerShellSession("owned-forwarded-stop");
        var invitation = Prepare(owner, script, new(2));
        var lease = Acquire(owner, invitation);
        try
        {
            var events = await owner.ExecuteOwnedDebugInvocationAsync(invitation, cancellation.Token);
            var first = await ReadStopAsync(events, token);
            Assert.Single(invitation.NativeBreakpoints);
            Assert.True(lease.TryResume(first.StopId, DebugResumeActionKind.Continue));
            Assert.IsType<DebuggerResumedEvent>(await events.ReadAsync(token));
            await child.WaitForAttachAsync(token);
            child.AttachGate.Release();
            // The child must pass through its forwarded native stop without parking on our lease.
            await child.TailGate.WaitForEntryAsync(token);
            Assert.False(child.Invocation.IsCompleted);
            await cancellation.CancelAsync();
            var summary = await FinishAsync(events, token);
            Assert.True(summary.WasStopped);
            Assert.DoesNotContain("controller tail", summary.OutputObjects);
            Assert.False(child.IsAttached);
            Assert.False(child.Invocation.IsCompleted);
            Assert.Equal(OwnedDebugLeaseEnd.InvocationRetired, await lease.Completion.WaitAsync(token));
            child.TailGate.Release();
            await child.Invocation.WaitAsync(token);
            Assert.Equal("child-tail", Assert.Single(child.Output).BaseObject);
        }
        finally
        {
            child.ReleaseGates();
        }
    }

    [Fact]
    public async Task InterveningAdmissionRetiresTheReservationAndChangedSourceNeverStarts()
    {
        using var deadline = Deadline();
        var token = deadline.Token;
        using var script = new Script("'original'\n");
        await using var owner = new PowerShellSession("owned-stale");
        var stale = Prepare(owner, script);
        var previous = Acquire(owner, stale);
        await FinishAsync(await owner.ExecuteAsync(new ExecutionRequest("'different invocation'"), token), token);
        Assert.Equal(OwnedDebugLeaseEnd.InvocationRetired, await previous.Completion.WaitAsync(token));
        await Assert.ThrowsAsync<InvalidOperationException>(() => owner.ExecuteOwnedDebugInvocationAsync(stale, token));
        var invitation = Prepare(owner, script);
        var lease = Acquire(owner, invitation);
        await File.WriteAllTextAsync(script.Path, "'replacement'", token);
        var summary = await FinishAsync(await owner.ExecuteOwnedDebugInvocationAsync(invitation, token), token);
        Assert.Contains("changed on disk", summary.DebugSourceError, StringComparison.Ordinal);
        Assert.Empty(summary.OutputObjects);
        Assert.Equal(OwnedDebugLeaseEnd.InvocationRetired, await lease.Completion.WaitAsync(token));
    }

    private static OwnedDebugInvocation Prepare(PowerShellSession session, Script script) =>
        Assert.IsType<OwnedDebugInvocation>(session.PrepareOwnedDebugInvocation(script.Path, script.Text));

    private static OwnedDebugInvocation Prepare(PowerShellSession session, Script script, OwnedScriptBreakpoint breakpoint) =>
        Assert.IsType<OwnedDebugInvocation>(session.PrepareOwnedDebugInvocation(script.Path, script.Text, [breakpoint]));

    private static OwnedDebugLease Acquire(PowerShellSession session, OwnedDebugInvocation invocation) =>
        Assert.IsType<OwnedDebugLease>(session.TryAcquireOwnedDebugLease(invocation, invocation.Identity));

    private static async Task<DebugStopInfo> ReadEntryAsync(ChannelReader<SessionEvent> events, CancellationToken token)
    {
        Assert.IsType<ExecutionStartedEvent>(await events.ReadAsync(token));
        return Assert.IsType<DebuggerStoppedEvent>(await events.ReadAsync(token)).StopInfo;
    }

    private static async Task<ExecutionSummary> FinishAsync(ChannelReader<SessionEvent> events, CancellationToken token)
    {
        var completions = new List<ExecutionCompletedEvent>();
        await foreach (var item in events.ReadAllAsync(token))
        {
            Assert.IsNotType<DebuggerStoppedEvent>(item);
            if (item is ExecutionCompletedEvent completion)
            {
                completions.Add(completion);
            }
        }
        return Assert.Single(completions).Summary;
    }

    private static CancellationTokenSource Deadline()
    {
        var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(15));
        return deadline;
    }

    private sealed class Script : IDisposable
    {
        private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("psa-owned-invocation-");

        public Script(string source)
        {
            Path = System.IO.Path.Combine(_directory.FullName, "owned script.ps1");
            Text = source;
            File.WriteAllText(Path, source);
        }

        public string Path { get; }
        public string Text { get; }
        public void Dispose() => _directory.Delete(recursive: true);
    }
}
