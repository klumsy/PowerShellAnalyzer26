using System.Collections;
using System.Management.Automation;
using System.Threading.Channels;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class InspectorSinglePropertyIntegrationTests
{
    [Fact]
    public async Task ReadsOnlyTheNamedGetterAndPatchesOnlyItsCachedProjection()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var owner = new PowerShellSession("single-read-owner");
        await using var other = new PowerShellSession("single-read-other");
        var target = Assert.Single((await RunAsync(owner, """
            $bag = [pscustomobject]@{ PSTypeName = 'PSA.SingleRead'; Label = 'Sensor'; LeftCalls = 0; RightCalls = 0 }
            $bag | Add-Member -MemberType ScriptProperty -Name 'Left *' -Value { $this.LeftCalls++; 21 }
            $bag | Add-Member ScriptProperty Right { $this.RightCalls++; 42 }
            $bag | Add-Member AliasProperty AliasRight Right
            $bag
            """, ct)).OutputObjects)!;
        var counters = PSObject.AsPSObject(target).Properties;
        counters["LeftCalls"].Value = counters["RightCalls"].Value = 0;

        var snapshot = Assert.IsType<ObjectInspectionSnapshot>(await owner.InspectObjectAsync(target, false, null, 0, ct));
        Assert.True(snapshot.HasDeferredReads);
        Assert.True(Entry(snapshot, "Left *").CanReadLive);
        Assert.False(Entry(snapshot, "AliasRight").CanReadLive);
        Assert.Null(await owner.ReadInspectorPropertyAsync(target, snapshot, "AliasRight", null, 0, ct));
        Assert.Null(await owner.ReadInspectorPropertyAsync(new PSObject(), snapshot, "Left *", null, 0, ct));
        Assert.Null(await other.ReadInspectorPropertyAsync(target, snapshot, "Left *", null, 0, ct));

        var updated = Assert.IsType<ObjectInspectionSnapshot>(
            await owner.ReadInspectorPropertyAsync(target, snapshot, "Left *", null, 0, ct));
        Assert.Equal("21", Entry(updated, "Left *").Value);
        Assert.False(Entry(updated, "Left *").CanReadLive);
        Assert.Equal("21", Child(updated, "Left *").DisplayValue);
        Assert.Equal("$.'Left *'", Child(updated, "Left *").CapturedPath);
        Assert.Same(Entry(snapshot, "Right"), Entry(updated, "Right"));
        Assert.Same(Child(snapshot, "Right"), Child(updated, "Right"));
        Assert.Contains("Left *=21", updated.RawText, StringComparison.Ordinal);
        Assert.True(updated.HasDeferredReads);
        Assert.Equal(1, AsInt(counters["LeftCalls"].Value));
        Assert.Equal(0, AsInt(counters["RightCalls"].Value));

        var second = Assert.IsType<ObjectInspectionSnapshot>(
            await owner.ReadInspectorPropertyAsync(target, updated, "Right", null, 0, ct));
        Assert.Same(Entry(updated, "Left *"), Entry(second, "Left *"));
        Assert.Equal("42", Entry(second, "Right").Value);
        Assert.True(second.HasDeferredReads); // Alias remains bulk-only.
        Assert.Equal(1, AsInt(counters["LeftCalls"].Value));
        Assert.Equal(1, AsInt(counters["RightCalls"].Value));
        var bulk = Assert.IsType<ObjectInspectionSnapshot>(await owner.InspectObjectAsync(target, false, null, 0, ct, evaluateDeferred: true));
        Assert.False(bulk.HasDeferredReads);
        Assert.Equal("42", Entry(bulk, "AliasRight").Value);
    }

    [Fact]
    public async Task ResolvesTypeDataInTheSessionThatCapturedTheSnapshot()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var first = new PowerShellSession("single-read-type-data-first");
        await using var second = new PowerShellSession("single-read-type-data-second");
        var target = new PSObject();
        target.TypeNames.Insert(0, "PSA.ReadOneTypeData");
        await ConfigureAsync(first, "first");
        await ConfigureAsync(second, "second");

        var firstSnapshot = Assert.IsType<ObjectInspectionSnapshot>(await first.InspectObjectAsync(target, false, null, 0, ct));
        var secondSnapshot = Assert.IsType<ObjectInspectionSnapshot>(await second.InspectObjectAsync(target, false, null, 0, ct));
        Assert.Null(await second.ReadInspectorPropertyAsync(target, firstSnapshot, "Owner", null, 0, ct));
        var left = Assert.IsType<ObjectInspectionSnapshot>(await first.ReadInspectorPropertyAsync(target, firstSnapshot, "Owner", null, 0, ct));
        var right = Assert.IsType<ObjectInspectionSnapshot>(await second.ReadInspectorPropertyAsync(target, secondSnapshot, "Owner", null, 0, ct));
        Assert.Equal("first", Entry(left, "Owner").Value);
        Assert.Equal("second", Entry(right, "Owner").Value);
        Assert.False(left.HasDeferredReads);
        Assert.False(right.HasDeferredReads);

        Task<ExecutionSummary> ConfigureAsync(PowerShellSession session, string label) => RunAsync(session, $$"""
            function Get-InspectorReadOwner { '{{label}}' }
            Update-TypeData -TypeName PSA.ReadOneTypeData -MemberType ScriptProperty -MemberName Owner -Value { Get-InspectorReadOwner }
            """, ct);
    }

    [Fact]
    public async Task CodePropertyCapturesAnOpaqueLeafWithoutFormattingOrEnumeratingTheReturnValue()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var session = new PowerShellSession("single-read-code");
        var probe = new GetterResultProbe();
        var target = new PSObject();
        target.Properties.Add(new PSNoteProperty("Probe", probe));
        target.Properties.Add(new PSCodeProperty("Selected", typeof(InspectorSinglePropertyIntegrationTests).GetMethod(nameof(ReadProbe))!));
        var snapshot = Assert.IsType<ObjectInspectionSnapshot>(await session.InspectObjectAsync(target, false, null, 0, ct));

        var updated = Assert.IsType<ObjectInspectionSnapshot>(
            await session.ReadInspectorPropertyAsync(target, snapshot, "Selected", null, 0, ct));
        Assert.Same(probe, Entry(updated, "Selected").RawValue);
        Assert.Equal(nameof(GetterResultProbe), Entry(updated, "Selected").Value);
        Assert.Empty(Child(updated, "Selected").Children);
        Assert.True(updated.HasDeferredReads);
        Assert.Equal(1, probe.Reads);
        Assert.Equal(0, probe.OtherCallbacks);

        target.Properties.Remove("Selected");
        target.Properties.Add(new PSAliasProperty("Selected", "Probe"));
        Assert.Null(await session.ReadInspectorPropertyAsync(target, snapshot, "Selected", null, 0, ct));
        Assert.Equal(1, probe.Reads);
        Assert.Equal(0, probe.OtherCallbacks);
    }

    [Fact]
    public async Task RejectsBusyAndCallerContextsAndKeepsExactPausedReadsPrivate()
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(12));
        var ct = timeout.Token;
        using var barrier = new PipelineTestBarrier();
        await using var session = new PowerShellSession("single-read-stop");
        var target = Assert.Single((await RunAsync(session, """
            $bag = [pscustomobject]@{ Label = 'Sensor' }
            $bag | Add-Member ScriptProperty Selected {
                $global:selectedReads++
                $Host.UI.WriteLine('private-inspector-line')
                24
            }
            $bag | Add-Member ScriptProperty Other { $global:otherReads++; 99 }
            $bag
            """, ct)).OutputObjects)!;
        await RunAsync(session, "$global:selectedReads = 0; $global:otherReads = 0", ct);
        var idle = Assert.IsType<ObjectInspectionSnapshot>(await session.InspectObjectAsync(target, false, null, 0, ct));
        var path = TestPaths.GetFixturePath("debug-script.ps1");
        Assert.NotNull(await session.ToggleLineBreakpointAsync(path, 6, cancellationToken: ct));
        var reader = await session.ExecuteAsync(new ExecutionRequest($"& '{path.Replace("'", "''")}'", ExecutionKind.File, path, path), ct);
        var stop = (await ReadStopAsync(reader, ct)).StopInfo;
        try
        {
            Assert.Null(await session.ReadInspectorPropertyAsync(target, idle, "Selected", null, 0, ct));
            var caller = Assert.IsType<ObjectInspectionSnapshot>(
                await session.InspectObjectAsync(target, false, stop, stop.ActiveFrameIndex + 1, ct));
            Assert.True(caller.IsPreview);
            Assert.Null(await session.ReadInspectorPropertyAsync(target, caller, "Selected", stop, stop.ActiveFrameIndex + 1, ct));
            var active = Assert.IsType<ObjectInspectionSnapshot>(
                await session.InspectObjectAsync(target, false, stop, stop.ActiveFrameIndex, ct));
            Assert.Null(await session.ReadInspectorPropertyAsync(target, active, "Selected", stop, stop.ActiveFrameIndex + 1, ct));
            var updated = Assert.IsType<ObjectInspectionSnapshot>(
                await session.ReadInspectorPropertyAsync(target, active, "Selected", stop, stop.ActiveFrameIndex, ct));
            Assert.Equal("24", Entry(updated, "Selected").Value);
            Assert.False(reader.TryPeek(out _));

            var command = session.ExecuteDebuggerCommandAsync(barrier.WaitScript, stop.ActiveFrameIndex, ct);
            await barrier.WaitUntilReachedAsync(ct);
            var queued = session.ReadInspectorPropertyAsync(target, updated, "Other", stop, stop.ActiveFrameIndex, ct);
            Assert.False(queued.IsCompleted);
            await session.ResumeDebuggerAsync(DebugResumeActionKind.Continue, ct);
            barrier.Release();
            await command.WaitAsync(ct);
            Assert.Null(await queued.WaitAsync(ct));
            await foreach (var item in reader.ReadAllAsync(ct))
            {
                Assert.DoesNotContain("private-inspector-line", item.ToString());
            }
            Assert.Null(await session.ReadInspectorPropertyAsync(target, updated, "Other", stop, stop.ActiveFrameIndex, ct));
            Assert.Equal([1, 0], (await RunAsync(session, "$global:selectedReads; $global:otherReads", ct)).OutputObjects.Select(AsInt));
        }
        finally
        {
            barrier.Release();
        }
    }

    public static object ReadProbe(PSObject target)
    {
        var probe = (GetterResultProbe)target.Properties["Probe"].Value;
        probe.Reads++;
        return probe;
    }

    private sealed class GetterResultProbe : IEnumerable
    {
        public int Reads;
        public int OtherCallbacks;

        public int OtherGetter => ++OtherCallbacks;
        public override string ToString() => (++OtherCallbacks).ToString();
        public IEnumerator GetEnumerator()
        {
            OtherCallbacks++;
            throw new InvalidOperationException("Do not enumerate the getter result.");
        }
    }

    private static ObjectInspectionEntry Entry(ObjectInspectionSnapshot snapshot, string name) =>
        Assert.Single(snapshot.SummaryEntries, entry => entry.Name == name);

    private static ObjectInspectionNode Child(ObjectInspectionSnapshot snapshot, string name) =>
        Assert.Single(Assert.Single(snapshot.Tree).Children, entry => entry.Name == name);

    private static int AsInt(object? value) => Assert.IsType<int>(value is PSObject wrapper ? wrapper.BaseObject : value);

    private static async Task<DebuggerStoppedEvent> ReadStopAsync(ChannelReader<SessionEvent> reader, CancellationToken ct)
    {
        await foreach (var item in reader.ReadAllAsync(ct))
        {
            if (item is DebuggerStoppedEvent stop)
            {
                return stop;
            }
        }
        throw new InvalidOperationException("The pipeline did not stop.");
    }

    private static async Task<ExecutionSummary> RunAsync(PowerShellSession session, string command, CancellationToken ct)
    {
        var reader = await session.ExecuteAsync(new ExecutionRequest(command), ct);
        await foreach (var item in reader.ReadAllAsync(ct))
        {
            if (item is ExecutionCompletedEvent completed)
            {
                Assert.Empty(completed.Summary.Errors);
                return completed.Summary;
            }
        }
        throw new InvalidOperationException("Missing execution summary.");
    }
}
