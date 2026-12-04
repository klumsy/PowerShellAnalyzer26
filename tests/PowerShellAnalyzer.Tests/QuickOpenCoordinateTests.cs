using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.Tests;

public sealed class QuickOpenCoordinateTests
{
    [Theory]
    [InlineData(1, 1, 0)]
    [InlineData(1, 2, 1)]
    [InlineData(2, 2, 4)]
    [InlineData(3, 2, 6)]
    [InlineData(4, 1, 7)]
    public void UsesOneBasedUtf16PositionsAcrossAllEditorLineEndings(int line, int column, int offset) =>
        Assert.Equal(offset, new QuickOpenCoordinate(line, column).GetOffset("a\r\nb\rc\n"));

    [Fact]
    public void RejectsCoordinatesBeyondLineOrContentInsteadOfClamping()
    {
        Assert.Equal(0, new QuickOpenCoordinate(1, 1).GetOffset(string.Empty));
        Assert.Equal(2, new QuickOpenCoordinate(1, 3).GetOffset("\ud83c\udf0a\r\n"));
        Assert.Contains("no column 3", Assert.Throws<ArgumentException>(() => new QuickOpenCoordinate(1, 3).GetOffset("a\r\nb")).Message);
        Assert.Contains("no line 2", Assert.Throws<ArgumentException>(() => new QuickOpenCoordinate(2, 1).GetOffset(string.Empty)).Message);
    }

    [Theory]
    [InlineData(@"C:\Workspace [north]\build.ps1:14:9", @"C:\Workspace [north]\build.ps1", 14, 9)]
    [InlineData(@"\\server\share\build.ps1:14", @"\\server\share\build.ps1", 14, 1)]
    [InlineData("/home/demo files/build.ps1:250", "/home/demo files/build.ps1", 250, 1)]
    [InlineData("scripts/release/build.ps1:2:1", "scripts/release/build.ps1", 2, 1)]
    public void NumericSuffixesLeaveFolderAndDriveSeparatorsUnchanged(string query, string expectedPath, int line, int column)
    {
        Assert.Equal(new QuickOpenCoordinate(line, column), QuickOpenCoordinate.Split(query, out var path));
        Assert.Equal(expectedPath, path);
    }
}
