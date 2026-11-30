using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.Tests;

public sealed class OwnedSourceExcerptTests
{
    [Fact]
    public void ExcerptPreservesSourceSeparatorsAndWhitespaceWithoutIncludingAdjacentLines()
    {
        var excerpt = OwnedSourceExcerpt.FromCapture("Outside\r\n  # Before\r\n\r$active = 1  \n  # After\r\n\t  \nOutside", 4,
            isExecution: false);

        Assert.NotNull(excerpt);
        Assert.Equal(2, excerpt.FirstLine);
        Assert.Equal(4, excerpt.MarkedLine);
        Assert.False(excerpt.IsExecution);
        Assert.False(excerpt.HasClippedLines);
        Assert.Equal("  # Before\r\n\r$active = 1  \n  # After\r\n\t  ", excerpt.Text);
    }

    [Fact]
    public void LongLineClipsWithoutInventingTextOrSplittingAPair()
    {
        var prefix = new string('x', OwnedSourceExcerpt.MaxLineLength - 1);
        var source = prefix + "\U0001F9EA tail\nnext line";
        var excerpt = OwnedSourceExcerpt.FromCapture(source, 1, isExecution: true);

        Assert.NotNull(excerpt);
        Assert.True(excerpt.HasClippedLines);
        Assert.Equal(prefix + "\nnext line", excerpt.Text);
        Assert.Null(OwnedSourceExcerpt.FromCapture(source, 3, isExecution: true));
        Assert.Null(OwnedSourceExcerpt.FromCapture(null, 1, isExecution: true));
    }
}
