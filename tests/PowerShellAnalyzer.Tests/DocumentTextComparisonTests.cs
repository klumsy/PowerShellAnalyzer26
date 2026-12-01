using System.Runtime.InteropServices;
using PowerShellAnalyzer.Application.Services;
using PowerShellAnalyzer.Infrastructure;

namespace PowerShellAnalyzer.Tests;

public sealed class DocumentTextComparisonTests
{
    [Fact]
    public void AlignsContextAfterInsertionAndCollapsesOnlyUnchangedLines()
    {
        var common = string.Concat(Enumerable.Range(1, 9).Select(n => $"common{n}\n"));
        var result = Assert.IsType<DocumentTextComparison.Result>(DocumentTextComparison.Compare(
            "original\n" + common + "end\n", "new\ninserted\n" + common + "done\n"));
        Assert.Equal(3, result.Added);
        Assert.Equal(2, result.Removed);
        var rows = result.Lines;
        Assert.Equal(new DocumentTextComparison.Line(1, null, "original", "LF", "-"), rows[0]);
        Assert.Equal(new DocumentTextComparison.Line(null, 2, "inserted", "LF", "+"), rows[2]);
        Assert.Equal(new DocumentTextComparison.Line(2, 3, "common1", "", ""), rows[3]);
        Assert.Equal("5 unchanged lines", Assert.Single(rows, row => row.IsGap).Text);
        Assert.Equal(new DocumentTextComparison.Line(10, 11, "common9", "", ""), rows[^3]);
        Assert.Equal(new DocumentTextComparison.Line(11, null, "end", "LF", "-"), rows[^2]);
        Assert.Equal(new DocumentTextComparison.Line(null, 12, "done", "LF", "+"), rows[^1]);
    }

    [Fact]
    public void DistinguishesLineEndingsAndMissingFinalNewline()
    {
        var result = DocumentTextComparison.Compare("aa\r\nbb\rcc\n", "aa\nbb\rcc")!;
        Assert.Equal(new[] { "CRLF", "LF", "", "LF", "EOF" }, result.Lines.Select(row => row.Ending));
        Assert.Equal(new[] { "-", "+", "", "-", "+" }, result.Lines.Select(row => row.Marker));
        Assert.Empty(DocumentTextComparison.Compare("same\r\n", "same\r\n")!.Lines);
        Assert.Equal(1, DocumentTextComparison.Compare("", "\n")!.Added);
        Assert.Equal(1, DocumentTextComparison.Compare("\n", "")!.Removed);
    }

    [Fact]
    public void BoundsAlignmentAndVisibleRowsButKeepsCounts()
    {
        Assert.Null(DocumentTextComparison.Compare("", new string('x', DocumentTextComparison.CharacterLimit + 1)));
        Assert.Null(DocumentTextComparison.Compare(string.Concat(Enumerable.Repeat("before\n", 1_000)),
            string.Concat(Enumerable.Repeat("after\n", 1_000))));
        var prefix = new string('\n', 10_000);
        var oneChange = DocumentTextComparison.Compare(prefix + "before", prefix + "after")!;
        Assert.Equal(4, oneChange.Lines.Count);
        Assert.Equal(10_001, oneChange.Lines[^1].EditorNumber);
        var limited = DocumentTextComparison.Compare("", new string('\n', 4_000))!;
        Assert.Equal(4_000, limited.Added);
        Assert.Equal(2_000, limited.Lines.Count);
        Assert.True(limited.HasClippedRows);
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        Assert.Throws<OperationCanceledException>(() => DocumentTextComparison.Compare("a", "b", cancelled.Token));
    }

    [Fact]
    public void LongLinePreviewDoesNotCutASurrogatePairOrTruncateTheSource()
    {
        var text = new string('x', 359) + "\U0001F680 end";
        var line = Assert.Single(DocumentTextComparison.Compare("", text)!.Lines);
        Assert.Equal(text, line.Text);
        Assert.Equal(new string('x', 359) + "...", line.Preview);
    }

    [Fact]
    public async Task BoundedFileReadUsesDecodedTextAndDistinguishesOverflowFromMissing()
    {
        var token = TestContext.Current.CancellationToken;
        var root = Directory.CreateTempSubdirectory("psa-bounded-disk-read-");
        try
        {
            var file = Path.Combine(root.FullName, "sample.ps1");
            const string text = "abcd\r\n";
            await File.WriteAllTextAsync(file, text, System.Text.Encoding.Unicode, token);
            var storage = new WorkspaceFileService();
            Assert.Equal(text, await storage.ReadTextWithinLimitAsync(file, text.Length, token));
            Assert.Null(await storage.ReadTextWithinLimitAsync(file, text.Length - 1, token));
            File.Delete(file);
            await Assert.ThrowsAsync<FileNotFoundException>(() => storage.ReadTextWithinLimitAsync(file, 100, token));
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task BoundedFileReadDoesNotWaitForAReplacementPipe()
    {
        Assert.SkipUnless(OperatingSystem.IsMacOS() || OperatingSystem.IsLinux(), "Named pipe fixture uses mkfifo.");
        var root = Directory.CreateTempSubdirectory("psa-compare-pipe-");
        var token = TestContext.Current.CancellationToken;
        try
        {
            var path = Path.Combine(root.FullName, "stream.ps1");
            Assert.Equal(0, MakeFifo(path, 0x180));
            var error = await Assert.ThrowsAsync<IOException>(() => new WorkspaceFileService().ReadTextWithinLimitAsync(path, 100, token)
                .WaitAsync(TimeSpan.FromSeconds(3), token));
            Assert.Contains("Only ordinary files", error.Message);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [DllImport("libc", EntryPoint = "mkfifo")]
    private static extern int MakeFifo([MarshalAs(UnmanagedType.LPUTF8Str)] string path, uint mode);
}
