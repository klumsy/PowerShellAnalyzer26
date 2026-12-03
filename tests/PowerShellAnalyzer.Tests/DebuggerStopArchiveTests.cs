using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Tests;

public sealed class DebuggerStopArchiveTests
{
    [Fact]
    public void RepeatedStopIdsAreScopedToAnExecutionAndAllRunsShareOneCapacity()
    {
        var archive = new DebuggerStopArchive();
        var point = new BreakpointInfo(1, "", 1, 0, true);
        var stop = new DebugStopInfo("", 0, 0, "", "", -1, [point], [], []) { StopId = 1, IsAttachedRunspace = true };
        var withHit = DebuggerStopArchive.Project(stop);
        var withoutHit = DebuggerStopArchive.Project(stop with { Breakpoints = [] });
        var now = DateTimeOffset.UtcNow;
        Assert.True(archive.Record(withHit, "First", now, runId: 10));
        var first = Assert.IsType<DebuggerStopArchive.RecordedStop>(archive.CaptureLatest(10, 1));
        Assert.True(archive.LatestHasBreakpointHits(10, 1));
        Assert.False(archive.LatestHasBreakpointHits(11, 1));
        Assert.True(archive.Record(withoutHit, "Second", now, runId: 20));
        Assert.Null(archive.CaptureLatest(10, 1));
        var second = Assert.IsType<DebuggerStopArchive.RecordedStop>(archive.CaptureLatest(20, 1));
        Assert.Equal("First", first.Reason);
        Assert.Equal("Second", second.Reason);
        Assert.False(archive.LatestHasBreakpointHits(20, 1));
        Assert.False(archive.Record(withHit with { StopId = 99 }, "Late", now, runId: 10));
        Assert.False(archive.Record(withHit, "Duplicate", now, runId: 20));
        Assert.Equal(new long[] { 2, 1 }, archive.Capture().Select(item => item.RunNumber));

        for (var id = 2; id <= DebuggerStopArchive.StopLimit; id++)
            Assert.True(archive.Record(withoutHit with { StopId = id }, "Second", now, runId: 20));
        var kept = archive.Capture();
        Assert.Null(archive.CaptureLatest(20, 1));
        Assert.Same(kept[0], archive.CaptureLatest(20, DebuggerStopArchive.StopLimit));
        Assert.Equal(DebuggerStopArchive.StopLimit, kept.Count);
        Assert.All(kept, item => Assert.Equal(2, item.RunNumber));
        Assert.Equal(33, kept[0].Number);
        Assert.Equal(2, kept[^1].Number);
        Assert.False(new DebuggerStopHistoryViewModel(kept, "Test").HasMultipleRuns);
    }

    [Fact]
    public void StoresDetachedDisplayMembersWithinPerLocalAndPerStopBudgets()
    {
        var children = Enumerable.Range(0, 80).Select(number =>
            new DebugCapturedLocalMember($"Item {number}", new string('x', 600), "String", [])
                { WatchSuffix = ".NotRetained" }).ToList();
        var captured = new DebugCapturedLocalStructure("stored items", children);
        var locals = Enumerable.Range(0, 20).Select(number =>
            new DebugVariableInfo($"item{number}", "Hashtable", "type only", new object()) { CapturedStructure = captured }).ToArray();
        var path = Path.GetFullPath("history.ps1");
        var execution = new DebugCallStackFrameInfo(0, "Test", path, 1, 1, "", locals) { HasVerifiedLocalScope = true };
        var caller = execution with { Index = 1 };
        var stop = new DebugStopInfo(path, 1, 1, "Test", "Test", 0, [], [execution, caller], locals);
        var recording = DebuggerStopArchive.Project(stop);
        children.Clear();

        var allLocals = recording.Frames.SelectMany(frame => frame.Locals).ToArray();
        var shapes = allLocals.Select(local => local.Structure).OfType<DebugCapturedLocalStructure>().ToArray();
        Assert.Equal(DebuggerStopArchive.MemberLimitPerStop, shapes.Sum(shape => shape.Members.Count));
        Assert.All(shapes, shape =>
        {
            Assert.False(shape.IsShapeComplete);
            Assert.Equal(DebuggerStopArchive.MemberLimitPerLocal, shape.Members.Count);
            Assert.All(shape.Members, member =>
            {
                Assert.Null(member.WatchSuffix);
                Assert.Null(member.ComparableField);
                Assert.Equal(512, member.Value.Length);
            });
        });
        Assert.All(allLocals, local => Assert.False(local.HasComparableValue));
        Assert.Empty(DebuggerStopArchive.Project(stop with { IsAttachedRunspace = true }).Execution.Locals);
    }

    [Fact]
    public void SnapshotsBoundedReportedHitsAndDoesNotCarryASelectionToAnUnrelatedStop()
    {
        var points = Enumerable.Range(1, 22).Select(id => new BreakpointInfo(id, "/workspace/Relay.ps1", 0, 0, true)
        {
            Kind = BreakpointKind.Variable, Target = "reading", Access = VariableBreakpointAccess.Write, HitCount = id,
            Condition = new string('x', 900), HitFilter = new(BreakpointHitMode.Multiple, 2)
        }).ToArray();
        points[1] = new(42, "", 0, 0, true) { Kind = BreakpointKind.Command, Target = "Invoke-Relay", HasCustomAction = true };
        var stop = new DebugStopInfo("", 0, 0, "", "", -1, points, [], []) { StopId = 4, IsAttachedRunspace = true };
        var archive = new DebuggerStopArchive();
        Assert.True(archive.Record(DebuggerStopArchive.Project(stop), "Attached runspace", DateTimeOffset.UtcNow, runId: 1));
        Assert.True(archive.Record(DebuggerStopArchive.Project(stop with { StopId = 5 }), "Attached runspace", DateTimeOffset.UtcNow, runId: 1));
        points[0] = points[0] with { Condition = "$false" };
        Assert.True(archive.Record(DebuggerStopArchive.Project(stop with { StopId = 6, Breakpoints = [] }), "Debugger stop", DateTimeOffset.UtcNow, runId: 1));
        var model = new DebuggerStopHistoryViewModel(archive.Capture(), "Test", initialBreakpointStopId: 4);
        Assert.True(model.ShowBreakpointHits);
        Assert.Equal("16 shown / 6 omitted", model.BreakpointHitSummary);
        var first = Assert.IsType<DebuggerStopArchive.RecordedBreakpointHit>(model.SelectedBreakpointHit);
        Assert.Equal(("Variable", "reading", "Write", "Every 2", "1"), (first.Kind, first.Target, first.Access, first.HitRule, first.HitCountText));
        Assert.Equal(512, first.Condition!.Length);
        Assert.Contains("Scope: /workspace/Relay.ps1", first.Details);
        Assert.Contains("Custom action (not captured)", model.BreakpointHits[1].Details);
        Assert.Equal("Unavailable", model.BreakpointHits[1].HitCountText);
        model.SelectedStop = model.Stops[1];
        Assert.Equal(first, model.BreakpointHits[0]);
        Assert.NotSame(first, model.BreakpointHits[0]);
        Assert.Same(model.BreakpointHits[0], model.SelectedBreakpointHit);
        model.SelectedStop = model.Stops[0];
        Assert.False(model.HasBreakpointHits);
        Assert.False(model.ShowBreakpointHits);
        model.SelectedBreakpointHit = first;
        Assert.Null(model.SelectedBreakpointHit);
        Assert.True(model.ShowLocals);
    }

    [Fact]
    public void BoundsCallerCapturesWithoutCollectingInfrastructureOrAmbiguousIndices()
    {
        var path = Path.GetFullPath("history.ps1");
        var locals = Enumerable.Range(0, 55).Select(index =>
            new DebugVariableInfo($"Capture{index}", "Int32", index.ToString(), new object())).ToArray();
        var frames = Enumerable.Range(0, 21).Select(index => new DebugCallStackFrameInfo(index,
            index is 0 ? "Entry" : "RepeatedCaller", path, index is 0 ? 1 : 2, 1, "", locals)
        {
            IsHostInfrastructure = index == 1,
            HasVerifiedLocalScope = index != 3,
            DataTips = new("first\nsecond\nthird\n", [])
        }).ToList();
        frames.Add(frames[2]);
        var stop = new DebugStopInfo(path, 1, 1, "Entry", "Entry", 0, [], frames, locals) { StopId = 12 };

        var capture = DebuggerStopArchive.Project(stop);
        Assert.Equal(DebuggerStopArchive.FrameLimit, capture.Frames.Count);
        Assert.Equal(9, capture.OmittedFrames);
        Assert.Equal(48, capture.Execution.Locals.Count);
        Assert.Equal(7, capture.Execution.OmittedLocals);
        Assert.DoesNotContain(capture.Frames, frame => frame.Index is 1 or 2);
        var unverified = Assert.Single(capture.Frames, frame => frame.Index == 3);
        Assert.Null(unverified.Source);
        Assert.Empty(unverified.Locals);
        Assert.False(unverified.HasVerifiedLocals);
        Assert.Null(unverified.JumpTarget);
        var verified = Assert.Single(capture.Frames, frame => frame.Index == 4);
        Assert.Equal(24, verified.Locals.Count);
        Assert.Equal(31, verified.OmittedLocals);
        Assert.True(verified.Source is { MarkedLine: 2, IsHistorical: true, IsExecution: false });
        Assert.Equal(new DebuggerStopArchive.RecordedSourceTarget(path, 2, 1,
            RuntimeErrorSource.Fingerprint("first\nsecond\nthird\n")!), verified.JumpTarget);
    }

    [Fact]
    public void RequiresAnExactVerifiedLocalPositionAndBoundedSourceForNavigation()
    {
        var path = Path.GetFullPath("history.ps1");
        const string script = "  Write-Output 'item'";
        var frame = new DebugCallStackFrameInfo(0, "Script", path, 1, 3, "", [])
        {
            HasVerifiedLocalScope = true,
            DataTips = new(script, [])
        };
        var stop = new DebugStopInfo(path, 1, 3, "Script", "history.ps1", 0, [], [frame], []);
        Assert.NotNull(DebuggerStopArchive.Project(stop).Execution.JumpTarget);
        Assert.Null(DebuggerStopArchive.Project(stop with { IsAttachedRunspace = true }).Execution.JumpTarget);
        Assert.Null(DebuggerStopArchive.Project(stop with { Column = 0 }).Execution.JumpTarget);
        Assert.Null(DebuggerStopArchive.Project(stop with { Column = script.Length + 2 }).Execution.JumpTarget);
        Assert.Null(DebuggerStopArchive.Project(stop with
        {
            ScriptPath = "history.ps1",
            CallStack = [frame with { ScriptPath = "history.ps1" }]
        }).Execution.JumpTarget);
        var oversized = DebuggerStopArchive.Project(stop with
        {
            CallStack = [frame with { DataTips = new(script + "\n#" + new string('x', 512 * 1024), []) }]
        }).Execution;
        Assert.NotNull(oversized.Source);
        Assert.Null(oversized.JumpTarget);
    }

    [Fact]
    public void BaselineKeepsTheExactRecordedFrameEvenWhenRecursiveNamesMatch()
    {
        var archive = new DebuggerStopArchive();
        Add(1, "100", "12", "1");
        Add(2, "200", "34", "2");
        var model = new DebuggerStopHistoryViewModel(archive.Capture(), "Test");
        model.SelectedStop = model.Stops[1];
        model.SelectedFrame = model.Frames[1];
        model.SetBaseline();
        Assert.Equal("Baseline: Stop 1 #1", model.BaselineLabel);
        Assert.False(model.IsComparing);

        model.SelectedFrame = model.Frames[2];
        Assert.Equal("Stop 1: #1 vs #2", model.ComparisonTitle);
        var sameStop = Assert.Single(model.ComparisonRows);
        Assert.Equal(("12", "1"), (sameStop.BaselineValue, sameStop.SelectedValue));

        model.SelectedStop = model.Stops[0];
        Assert.Same(model.Stops[0].ExecutionFrame, model.SelectedFrame);
        model.SelectedFrame = model.Stops[1].Frames[1]; // A row from the older stop cannot retarget the new stop.
        Assert.Same(model.Stops[0].ExecutionFrame, model.SelectedFrame);
        model.SelectedFrame = model.Frames[1];
        Assert.Equal("Stop 1 vs Stop 2", model.ComparisonTitle);
        Assert.Contains("#1", model.ComparisonFrames);
        var acrossStops = Assert.Single(model.ComparisonRows);
        Assert.Equal(("12", "34"), (acrossStops.BaselineValue, acrossStops.SelectedValue));

        void Add(int id, params string[] values)
        {
            var frames = values.Select((value, index) => DebuggerStopArchive.ProjectFrame(index, index == 0,
                "Invoke-Recursive", "test.ps1:5", null,
                [new("reading", "Int32", value, null, null) { HasComparableValue = true }], 1, true)).ToArray();
            Assert.True(archive.Record(new(id, frames[0], frames, 0), "Step", DateTimeOffset.UtcNow, runId: 1));
        }
    }
}
