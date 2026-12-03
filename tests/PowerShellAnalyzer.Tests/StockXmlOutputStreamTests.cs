using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.Tests;

public sealed class StockXmlOutputStreamTests
{
    private const string Declaration = """<?xml version="1.0" encoding="utf-8"?>""";

    [Fact]
    public void JoinsObjectsWithoutTreatingAnythingAfterTheClosingTagAsXml()
    {
        var stream = new StockXmlOutputStream();
        var chunks = new[] { Declaration, "<Objects>", "<Object />", "<Object>sample</Object>", "</Objects>" };
        foreach (var chunk in chunks[..^1])
        {
            Assert.True(stream.TryAppend(chunk, out var pending));
            Assert.Null(pending);
        }
        Assert.True(stream.TryAppend(chunks[^1], out var ready));
        Assert.Equal(string.Join(Environment.NewLine, chunks) + Environment.NewLine, ready!.Buffer!.ToString());
        Assert.False(stream.IsActive);
        Assert.False(stream.TryAppend("ordinary console output", out _));
    }

    [Theory]
    [InlineData("ordinary output")]
    [InlineData("<ObjectPreview><Object /></ObjectPreview>")]
    [InlineData("<Object><Property Name='Partial' />")]
    [InlineData("</Objects>then extra output")]
    [InlineData(null)]
    public void InterruptionCannotUseTheOldDeclarationOrBody(string? interruption)
    {
        var stream = new StockXmlOutputStream();
        Assert.True(stream.TryAppend(Declaration, out _));
        Assert.True(stream.TryAppend("<Objects>", out _));
        Assert.True(stream.TryAppend("<Object>retired</Object>", out _));
        Assert.False(stream.TryAppend(interruption, out var aborted));
        Assert.Null(aborted);
        Assert.False(stream.TryAppend("</Objects>", out _));

        Assert.True(stream.TryAppend(Declaration, out _));
        Assert.True(stream.TryAppend("<Objects>", out _));
        Assert.True(stream.TryAppend("</Objects>", out var empty));
        Assert.DoesNotContain("retired", empty!.Buffer!.ToString());
    }

    [Fact]
    public void ReachingTheBudgetDiscardsTheBufferAndDoesNotPoisonTheNextDocument()
    {
        var stream = new StockXmlOutputStream(characterLimit: 80);
        Assert.True(stream.TryAppend(Declaration, out _));
        Assert.True(stream.TryAppend("<Objects>", out _));
        Assert.True(stream.TryAppend("<Object>" + new string('x', 200) + "</Object>", out _));
        Assert.True(stream.TryAppend("</Objects>", out var oversized));
        Assert.NotNull(oversized);
        Assert.Null(oversized.Buffer);

        Assert.True(stream.TryAppend(Declaration, out _));
        Assert.True(stream.TryAppend("<Objects>", out _));
        Assert.True(stream.TryAppend("</Objects>", out var next));
        Assert.NotNull(next!.Buffer);
    }
}
