using PowerShellAnalyzer.Application.Services;

namespace PowerShellAnalyzer.Tests;

public sealed class DocumentTextMergeTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("one\ntwo\nthree\n", "ONE\ntwo\nthree\n", "one\ntwo\nTHREE\n", "ONE\ntwo\nTHREE\n")]
    [InlineData("a\r\nb\rc\n", "a\r\nnew\r\nb\rc\n", "a\r\nb\rC\n", "a\r\nnew\r\nb\rC\n")]
    [InlineData("abc\n", "prefix\nabc\n", "ABC\n", "prefix\nABC\n")]
    [InlineData("a\nb\nc\n", "a\nc\n", "a\nb\nsecond\nc\n", "a\nsecond\nc\n")]
    [InlineData("kept\nold\nlast", "kept\nnew\nlast", "kept\nnew\nlast", "kept\nnew\nlast")]
    [InlineData("a\r\nxyz\n", "a\r\nxyz\n", "a\r\nxyz", "a\r\nxyz")]
    [InlineData("", "", "\r\n", "\r\n")]
    public void CombinesDisjointIdenticalAndOneSidedChangesWithoutNormalizingText(string baseline, string editor, string disk, string expected)
    {
        var plan = DocumentTextMerge.Review(baseline, editor, disk, Token)!;
        Assert.Empty(plan.Conflicts);
        var merged = plan.Compose([])!;
        Assert.Equal(expected, merged.Text);
        VerifyPatches(editor, merged);
    }

    [Theory]
    [InlineData("header\n", "header\neditor\n", "header\ndisk\n", 2, 0)]
    [InlineData("one\n", "one", "one\ndisk\n", 1, 1)]
    [InlineData("a\nb\nc\nd\n", "a\nd\n", "a\nb\ninserted\nc\nd\n", 2, 2)]
    [InlineData("a\nb\nc\nd\ne\n", "a\neditor\nd\ne\n", "a\nb\ndisk\ne\n", 2, 3)]
    public void OverlapDeleteAndEofChangesRequireAnExplicitChoice(string baseline, string editor, string disk, int line, int length)
    {
        var plan = DocumentTextMerge.Review(baseline, editor, disk, Token)!;
        var conflict = Assert.Single(plan.Conflicts);
        Assert.Equal((line, length), (conflict.FirstLine, conflict.LineCount));
        Assert.Null(plan.Compose([]));
        Assert.Null(plan.Compose([DocumentTextMerge.Choice.Unresolved]));
        var keep = plan.Compose([DocumentTextMerge.Choice.Editor])!;
        Assert.Equal(editor, keep.Text);
        Assert.Empty(keep.Edits);
        var take = plan.Compose([DocumentTextMerge.Choice.Disk])!;
        Assert.Equal(disk, take.Text);
        VerifyPatches(editor, take);
    }

    [Fact]
    public void DistinctConflictsCanBeResolvedIndependentlyAndRetainBothIndependentChanges()
    {
        const string baseline = "top\r\nkeep1\nentry\nkeep2\nmode\nkeep3\nlast";
        const string editor = "my top\r\nkeep1\nmy entry\nkeep2\nmy mode\nkeep3\nlast";
        const string disk = "top\r\nkeep1\ntheir entry\nkeep2\ntheir mode\nkeep3\ntheir last";
        var plan = DocumentTextMerge.Review(baseline, editor, disk, Token)!;
        Assert.Equal([3, 5], plan.Conflicts.Select(conflict => conflict.FirstLine));
        var composition = plan.Compose([DocumentTextMerge.Choice.Editor, DocumentTextMerge.Choice.Disk])!;
        Assert.Equal("my top\r\nkeep1\nmy entry\nkeep2\ntheir mode\nkeep3\ntheir last", composition.Text);
        VerifyPatches(editor, composition);
    }

    [Fact]
    public void OffsetEditsReproduceTheMergeAcrossRepeatedLinesAndMixedDelimiters()
    {
        var random = new Random(731);
        var values = new[] { "x\r\n", "\n", "b\r", "x\n", "x\r\n", "last" };
        string Text() => string.Concat(Enumerable.Range(0, random.Next(19)).Select(_ => values[random.Next(values.Length)]));
        for (var i = 0; i < 420; i++)
        {
            var baseline = Text();
            var editor = Text();
            var disk = Text();
            var plan = DocumentTextMerge.Review(baseline, editor, disk, Token)!;
            var choices = plan.Conflicts.Select(_ => random.Next(2) == 0 ? DocumentTextMerge.Choice.Editor : DocumentTextMerge.Choice.Disk).ToArray();
            VerifyPatches(editor, plan.Compose(choices)!);
            Assert.Equal(editor, DocumentTextMerge.Review(baseline, editor, baseline, Token)!.Compose([])!.Text);
            Assert.Equal(disk, DocumentTextMerge.Review(baseline, baseline, disk, Token)!.Compose([])!.Text);
            Assert.Equal(editor, DocumentTextMerge.Review(baseline, editor, editor, Token)!.Compose([])!.Text);
        }
    }

    [Fact]
    public void RefusesAnOverBudgetOrCancelledReviewRatherThanReturningAPartialMerge()
    {
        Assert.Null(DocumentTextMerge.Review("", "", new string('a', DocumentTextComparison.CharacterLimit + 1), Token));
        Assert.Null(DocumentTextMerge.Review(string.Concat(Enumerable.Repeat("a\n", 1_000)), "", string.Concat(Enumerable.Repeat("b\n", 1_000)), Token));
        Assert.Throws<OperationCanceledException>(() => DocumentTextMerge.Review("a", "b", "c", new CancellationToken(true)));
    }

    private static void VerifyPatches(string editor, DocumentTextMerge.Composition composition)
    {
        var revised = editor;
        foreach (var edit in composition.Edits.Reverse())
        {
            Assert.Equal(edit.Before, revised.AsSpan(edit.Offset, edit.Before.Length).ToString());
            revised = revised.Remove(edit.Offset, edit.Before.Length).Insert(edit.Offset, edit.After);
        }
        Assert.Equal(composition.Text, revised);
    }
}
