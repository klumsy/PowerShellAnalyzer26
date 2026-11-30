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

    [Fact]
    public void ExactLateColumnSurvivesBoundedClippingAsAnUnmodifiedSourceSlice()
    {
        const string statement = "$focus = 42";
        var line = new string('x', 299) + "\U0001F9EA" + new string(' ', 72) + statement + new string('y', 300);
        var column = line.IndexOf(statement, StringComparison.Ordinal) + 1;
        var excerpt = Assert.IsType<OwnedSourceExcerpt>(OwnedSourceExcerpt.FromCapture(line + "\r\n next", 1,
            isExecution: true, targetColumn: column));

        Assert.True(excerpt.HasClippedLines);
        Assert.Equal(column, excerpt.MarkedColumn);
        var shownColumn = Assert.IsType<int>(excerpt.ExcerptColumn);
        var shown = excerpt.Text[..excerpt.Text.IndexOf('\r')];
        Assert.InRange(shown.Length, statement.Length, OwnedSourceExcerpt.MaxLineLength);
        Assert.False(char.IsLowSurrogate(shown[0]));
        Assert.Equal(line.Substring(column - shownColumn, shown.Length), shown);
        Assert.StartsWith(statement, shown[(shownColumn - 1)..]);
        Assert.EndsWith("\r\n next", excerpt.Text);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    [InlineData(99)]
    public void InvalidColumnDoesNotInventAPosition(int column)
    {
        var excerpt = Assert.IsType<OwnedSourceExcerpt>(OwnedSourceExcerpt.FromCapture("\U0001F9EA tail", 1,
            isExecution: false, targetColumn: column));

        Assert.Null(excerpt.MarkedColumn);
        Assert.Null(excerpt.ExcerptColumn);
    }
}
