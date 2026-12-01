using PowerShellAnalyzer.Application.Models;
using static PowerShellAnalyzer.Application.Models.CapturedPropertyComparison.Difference;

namespace PowerShellAnalyzer.Tests;

public sealed class CapturedPropertyComparisonTests
{
    [Fact]
    public void ComparesFrozenDisplaysAndTypesWithoutKeepingOrFormattingTheOriginalValues()
    {
        var token = TestContext.Current.CancellationToken;
        var original = new ThrowOnFormat();
        var source = new List<ObjectInspectionEntry>
        {
            new("Same", "passive", original, typeof(ThrowOnFormat)),
            new("Count", "3", 3, typeof(int)),
            new("Null", "<null>"),
            new("Old", "legacy", "legacy", typeof(string)),
            new("Deferred", "Not read", IsError: true),
            new("Failed", "<error>", IsError: true)
        };
        var baseline = CapturedPropertyComparison.Capture("first", Snapshot(source), token);
        source[1] = new("Count", "mutated", "");
        var current = CapturedPropertyComparison.Capture("second", Snapshot([
            new("Same", "passive", new ThrowOnFormat(), typeof(ThrowOnFormat)),
            new("count", "3", "3", typeof(string)),
            new("Null", "<null>", "<null>"),
            new("New", "ready", "ready", typeof(string)),
            new("Deferred", "42", 42, typeof(int)),
            new("Failed", "<error>", IsError: true)
        ]), token);
        var rows = CapturedPropertyComparison.Compare(baseline, current, token);
        Assert.Equal(new[] { Changed, Unavailable, Unavailable, Added, Changed, Removed, SameDisplay },
            rows.Select(row => row.Kind));
        var typed = rows[0];
        Assert.Equal("count", typed.Name);
        Assert.Equal("3", typed.BaselineValue);
        Assert.Equal("3", typed.CurrentValue);
        Assert.Equal(typeof(int).FullName, typed.BaselineType);
        Assert.Equal(typeof(string).FullName, typed.CurrentType);
        Assert.Equal("3  [Int32]", typed.BaselineCell);
        Assert.Equal("3  [String]", typed.CurrentCell);
        Assert.Equal("Not read", rows[1].BaselineValue);
        Assert.Equal("(not present)", rows[3].BaselineValue);
        Assert.Equal("(not present)", rows[5].CurrentValue);
    }

    [Fact]
    public void AnOmittedPropertyCannotImplyThatItWasAddedOrRemovedFromAPreview()
    {
        var token = TestContext.Current.CancellationToken;
        var baseline = CapturedPropertyComparison.Capture("Preview", Snapshot([new("Old", "1")], preview: true), token);
        var current = CapturedPropertyComparison.Capture("Current", Snapshot([new("New", "2")]), token);
        var rows = CapturedPropertyComparison.Compare(baseline, current, token);
        Assert.Equal(Unavailable, rows[0].Kind);
        Assert.Equal("(not captured)", rows[0].BaselineValue);
        Assert.Equal(Removed, rows[1].Kind);
        Assert.Equal(Unavailable, CapturedPropertyComparison.Compare(current, baseline, token)[0].Kind);
    }

    private static ObjectInspectionSnapshot Snapshot(IReadOnlyList<ObjectInspectionEntry> entries, bool preview = false) =>
        new("details", entries, [], "Sample", "", preview);

    private sealed class ThrowOnFormat
    {
        public override string ToString() => throw new InvalidOperationException("Comparison must use the captured display.");
    }
}
