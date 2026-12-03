using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Tests;

public sealed class TracepointMessageTemplateTests
{
    [Fact]
    public void RendersOnlyPlainCaptureIndicesAndNeverReparsesCapturedText()
    {
        const string message = "{{relay}} {1} / {0} / {1} $?";
        Assert.True(TracepointMessageTemplate.TryCreate(message, 2, out var template, out var error));
        Assert.Null(error);
        Assert.Equal("{relay} <unavailable> / {1} $(literal) / <unavailable> $?", template!.Render(
            [new("first", "System.String", "{1} $(literal)", true), new("missing", "", "<unavailable>", false)]));
    }

    [Theory]
    [InlineData("{0,1000000}")]
    [InlineData("{0:C}")]
    [InlineData("{17}")]
    [InlineData("{01}")]
    [InlineData("{-1}")]
    [InlineData("{name}")]
    [InlineData("prefix }")]
    [InlineData("prefix {0")]
    public void RejectsOutOfRangeMalformedAndPotentiallyExpensiveFormatting(string message)
    {
        Assert.False(TracepointMessageTemplate.TryCreate(message, 16, out var template, out var error));
        Assert.Null(template);
        Assert.NotNull(error);
    }

    [Fact]
    public void ClipsRenderedMessagesAtTheLimitWithoutSplittingSurrogatePairs()
    {
        var prefix = new string('a', TracepointMessageTemplate.MaxLength - 1);
        Assert.True(TracepointMessageTemplate.TryCreate("{0}{1}", 2, out var template, out _));
        var rendered = template!.Render([new("a", "String", prefix, true), new("b", "String", "\U0001F6A2 after", true)]);
        Assert.Equal(prefix, rendered);
    }
}
