using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Tests;

public sealed class DebuggerStopArchiveTests
{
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
        var verified = Assert.Single(capture.Frames, frame => frame.Index == 4);
        Assert.Equal(24, verified.Locals.Count);
        Assert.Equal(31, verified.OmittedLocals);
        Assert.True(verified.Source is { MarkedLine: 2, IsHistorical: true, IsExecution: false });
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
            Assert.True(archive.Record(new(id, frames[0], frames, 0), "Step", DateTimeOffset.UtcNow));
        }
    }
}
