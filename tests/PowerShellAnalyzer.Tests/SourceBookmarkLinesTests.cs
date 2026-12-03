using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.Tests;

public sealed class SourceBookmarkLinesTests
{
    [Theory]
    [InlineData("alpha\r\nbeta\r\ngamma", "alpha\r\n# inserted\r\nbeta\r\ngamma", 2, 3)]
    [InlineData("alpha\r\nbeta\r\ngamma", "alpha\r\ngamma", 2, 0)]
    [InlineData("alpha\r\nbeta\r\ngamma", "alpha\r\ngamma", 3, 2)]
    [InlineData("alpha\nbeta", "alphabeta", 2, 1)]
    [InlineData("alpha\nbeta", "alpha\nnew", 2, 2)]
    [InlineData("alpha\nbeta\n", "alpha\n", 2, 0)]
    [InlineData("alpha\nbeta", "alpha\n", 2, 0)]
    [InlineData("alpha\n", "alpha", 2, 0)]
    [InlineData("alpha\rbeta", "alpha\r\nbeta", 2, 2)]
    [InlineData("alpha\nbeta", "alpha\r\nbeta", 2, 2)]
    public void BookmarksTrackTheOriginalLineWhenItStillExists(string prior, string after, int mark, int expected)
    {
        var actual = SourceBookmarkLines.Remap([mark], prior, after, SourceTextEdit.Between(prior, after));
        Assert.Equal(expected == 0 ? [] : [expected], actual);
    }

    [Fact]
    public void JoinedLinesDeduplicateTheirMarks()
    {
        Assert.Equal([1, 2], SourceBookmarkLines.Remap([1, 2, 3], "a\r\nb\rc", "ab\rc", new(1, "\r\n", "")));
    }
}
