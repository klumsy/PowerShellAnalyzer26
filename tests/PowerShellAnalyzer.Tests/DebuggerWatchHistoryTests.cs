using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.Tests;

public sealed class DebuggerWatchHistoryTests
{
    [Fact]
    public void ReplacesOneFrameAtOneStopWithoutChangingAnExistingReview()
    {
        var entry = new DebuggerWatchEntryViewModel("$reading");
        var history = entry.History;
        history.Record(1, 1, 0, "Active", "Stored", "12", null);
        history.Record(1, 1, 1, "Caller", "Stored", "86", null);
        var earlier = Assert.IsType<DebuggerWatchHistorySnapshot>(history.Capture(entry.Expression));
        history.Record(1, 1, 0, "Active", "Evaluated", "34", null);
        history.Record(2, 1, 0, "Active", "Stored", "42", null);
        var rows = history.Capture(entry.Expression)!.Rows;
        Assert.Equal(["42", "34", "86"], rows.Select(item => item.Value));
        Assert.Equal(["Stored", "Evaluated", "Stored"], rows.Select(item => item.Source));
        Assert.Equal(["86", "12"], earlier.Rows.Select(item => item.Value));
        entry.Expression = "$other";
        Assert.False(history.HasCaptures);
        Assert.Null(history.Capture(entry.Expression));
        Assert.Equal("$reading", earlier.Expression);
    }

    [Fact]
    public void BoundsTheNumberAndSizeOfCapturesAndKeepsAnEmptyString()
    {
        var history = new DebuggerWatchHistory();
        for (var stop = 1; stop <= 20; stop++)
            history.Record(1, stop, 0, "Window", "Stored", stop.ToString(), null);
        history.Record(1, 21, 0, "Window", "Stored", new string('x', 1020) + "\U0001F680overflow", null);
        history.Record(1, 22, 0, "Window", "Stored", string.Empty, null);
        var rows = history.Capture("$reading")!.Rows;
        Assert.Equal(DebuggerWatchHistory.Limit, rows.Count);
        Assert.Equal("Stop 7", rows[^1].Point);
        Assert.Equal("(empty string)", rows[0].ValuePreview);
        Assert.False(rows[0].IsClipped);
        Assert.True(rows[1].IsClipped);
        Assert.Equal(new string('x', 1020) + "...", rows[1].Value);
    }
}
