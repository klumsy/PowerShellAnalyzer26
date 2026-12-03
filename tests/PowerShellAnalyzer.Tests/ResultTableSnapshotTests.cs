using System.Management.Automation;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Application.Services;

namespace PowerShellAnalyzer.Tests;

public sealed class ResultTableSnapshotTests
{
    private readonly ResultTableProjectionService _service = new();

    [Fact]
    public void ScalarPatchKeepsOldSnapshotsAndTouchesOnlyExactOccurrences()
    {
        var target = Note(10);
        var lookalike = Note(10);
        var original = _service.Project(new object?[] { target, lookalike, null });
        var appended = _service.Append(original, new object?[] { target, Note(20), target });
        var patched = ResultTableProjectionService.ReplaceCapturedScalar(appended, target, "Signal", 10, 25);
        var replayed = ResultTableProjectionService.ReplaceCapturedScalar(patched, target, "Signal", 25, 30);

        Assert.Equal(new[] { "10", "10", "" }, original.Rows.Select(row => row["Signal"]));
        Assert.Equal(new[] { "10", "10", "", "10", "20", "10" }, appended.Rows.Select(row => row["Signal"]));
        Assert.Equal(new[] { "25", "10", "", "25", "20", "25" }, patched.Rows.Select(row => row["Signal"]));
        Assert.Equal(new double?[] { 30, 10, null, 30, 20, 30 }, replayed.Rows.Select(row => row.GetCapturedChartNumber("Signal")));
        Assert.Equal(Enumerable.Range(0, 6), replayed.Rows.Select(row => row.OutputIndex));
        Assert.Same(appended.Rows[1], replayed.Rows[1]);
        Assert.Same(replayed, ResultTableProjectionService.ReplaceCapturedScalar(replayed, target, "Signal", 10, 99));
        Assert.Same(replayed, ResultTableProjectionService.ReplaceCapturedScalar(replayed, Note(30), "Signal", 30, 99));
    }

    [Fact]
    public void SequencePatchChecksTheCapturedReferenceAcrossAppends()
    {
        var previous = new[] { 1, 2 };
        var target = Note(previous);
        var lookalike = Note(previous);
        var first = _service.Project(new[] { target, lookalike });
        var appended = _service.Append(first, new[] { target });
        var next = new[] { 3, 4 };
        var patched = ResultTableProjectionService.ReplaceCapturedSequencePreview(appended, target, "Signal", previous, next, "3, 4");
        var replayed = ResultTableProjectionService.ReplaceCapturedSequencePreview(patched, target, "Signal", next, new[] { 5 }, "5");

        Assert.Same(appended.Rows[1], replayed.Rows[1]);
        Assert.Equal(new[] { "5", "1, 2", "5" }, replayed.Rows.Select(row => row["Signal"]));
        Assert.Equal(new[] { "1, 2", "1, 2", "1, 2" }, appended.Rows.Select(row => row["Signal"]));
        Assert.Same(replayed, ResultTableProjectionService.ReplaceCapturedSequencePreview(replayed, target, "Signal", previous, next, "3, 4"));
    }

    [Fact]
    public void SmallAppendAndPatchDoNotAllocateAnotherFullResultTable()
    {
        const int count = 50_000;
        var target = Note(10);
        var values = new object?[] { target };
        var original = _service.Project(Enumerable.Repeat<object?>(null, count - 1).Append(target));
        var warm = _service.Append(original, values);
        _ = ResultTableProjectionService.ReplaceCapturedScalar(warm, target, "Signal", 10, 11);

        var beforeAppend = GC.GetAllocatedBytesForCurrentThread();
        var appended = _service.Append(original, values);
        var appendBytes = GC.GetAllocatedBytesForCurrentThread() - beforeAppend;
        var beforePatch = GC.GetAllocatedBytesForCurrentThread();
        var patched = ResultTableProjectionService.ReplaceCapturedScalar(appended, target, "Signal", 10, 11);
        var patchBytes = GC.GetAllocatedBytesForCurrentThread() - beforePatch;

        TestContext.Current.TestOutputHelper?.WriteLine($"50,000 rows: append {appendBytes:N0} bytes; patch {patchBytes:N0} bytes.");
        Assert.True(appendBytes < 64 * 1024, $"Single-row append allocated {appendBytes:N0} bytes.");
        Assert.True(patchBytes < 64 * 1024, $"Two-occurrence patch allocated {patchBytes:N0} bytes.");
        Assert.Equal(count + 1, patched.Rows.Count);
        Assert.Equal("11", patched.Rows[count - 1]["Signal"]);
        Assert.Equal("11", patched.Rows[count]["Signal"]);
        Assert.Same(original.Rows[0], patched.Rows[0]);
    }

    private static PSObject Note(object value)
    {
        var item = new PSObject();
        item.Properties.Add(new PSNoteProperty("Signal", value));
        return item;
    }
}
