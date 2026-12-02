using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class ConsoleFindCorpusTests
{
    [Fact]
    public async Task OrdersLiteralMatchesAndMapsVisibleOffsetsWithoutReadingRawObjects()
    {
        await using var session = new PowerShellSession("console-find");
        var runspace = new RunspaceTabViewModel("console-find", session);
        var block = new ConsoleTranscriptBlockViewModel("PSA26> ", "write [x]") { CompletionPromptText = "done [X]" };
        runspace.TranscriptBlocks.Add(block);
        block.Entries.Add(new("output", "first", null, default));
        block.Entries.Add(new("output", "", new UnreadableValue(), default));
        block.Entries.Add(new("warning", "[X] again [x]", new UnreadableValue(), default));
        var (hits, partial) = ConsoleFindCorpus.Capture(runspace).Find("[x]", TestContext.Current.CancellationToken);
        Assert.False(partial);
        Assert.Equal([ConsoleFindSection.Command, ConsoleFindSection.Output, ConsoleFindSection.Output, ConsoleFindSection.Prompt],
            hits.Select(hit => hit.Section));
        Assert.Equal("[X]", block.OutputTranscriptText.Substring(ConsoleFindCorpus.LocateOffset(hits[1]), 3));
        Assert.Equal("[x]", block.OutputTranscriptText.Substring(ConsoleFindCorpus.LocateOffset(hits[2]), 3));
        block.Entries[2] = new("warning", "different", null, default);
        Assert.Equal(-1, ConsoleFindCorpus.LocateOffset(hits[1]));
    }

    [Fact]
    public async Task ReportsItsBoundAndPrefersRecentMatches()
    {
        await using var session = new PowerShellSession("console-find-limit");
        var runspace = new RunspaceTabViewModel("console-find-limit", session);
        var block = new ConsoleTranscriptBlockViewModel("", "");
        runspace.TranscriptBlocks.Add(block);
        block.Entries.Add(new("output", new string('x', 2333), null, default));
        var token = TestContext.Current.CancellationToken;
        var (hits, partial) = ConsoleFindCorpus.Capture(runspace).Find("x", token);
        Assert.True(partial);
        Assert.Equal(1000, hits.Length);
        Assert.Equal(2332, hits[^1].Offset);
        Assert.Equal(1333, hits[0].Offset);
    }

    private sealed class UnreadableValue
    {
        public override string ToString() => throw new InvalidOperationException();
    }
}
