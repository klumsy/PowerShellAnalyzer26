using PowerShellAnalyzer.App.Editor;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Tests;

public sealed class CommandSignatureDraftAnchorTests
{
    [Theory]
    [InlineData("  Get-Process -Name a", "Get-Process -Name a", 2, 0)]
    [InlineData("Get-Process -Name a", "  Get-Process -Name a", 0, 2)]
    [InlineData("1; Get-Process -Name a", "22; Get-Process -Name a", 3, 4)]
    [InlineData("Get-Process -Name aaa", "Get-Process -Name aa", 0, 0)]
    [InlineData("Get-Process -Name a", "Get-Process -Name a; Get-Process -Name b", 0, 0)]
    public void EditsOnEitherSideKeepOrRebaseTheExactName(string original, string edited, int oldStart, int newStart)
    {
        var anchor = Assert.IsType<CommandSignatureDraftAnchor>(CommandSignatureDraftAnchor.Create(original, Help(oldStart)));
        var rebased = Assert.IsType<CommandSignatureDraftAnchor>(anchor.Rebase(edited));
        Assert.Equal(edited, rebased.Text);
        Assert.Equal(newStart, rebased.Start);
        Assert.True(rebased.Matches(CommandSignatureDraftAnchor.Create(edited, Help(newStart))));
    }

    [Theory]
    [InlineData("Get-Process -Name a", "Get-Item -Name a")]
    [InlineData("Get-Process", "Get-Process; Get-Process")]
    [InlineData("Get-Process; Get-Process", "Get-Process")]
    public void ReplacedOrAmbiguousCommandTokensCannotRetarget(string original, string edited)
    {
        var anchor = Assert.IsType<CommandSignatureDraftAnchor>(CommandSignatureDraftAnchor.Create(original, Help(0)));
        Assert.Null(anchor.Rebase(edited));
    }

    [Fact]
    public void QuotedInvocationUsesTheSdkNameExtentAndCannotMatchANearbyInvocation()
    {
        const string original = "& 'Get-Process' -Name a; Get-Process -Name b";
        var anchor = Assert.IsType<CommandSignatureDraftAnchor>(CommandSignatureDraftAnchor.Create(original,
            Help(0) with { InvocationNameEndOffset = "& 'Get-Process'".Length }));
        Assert.NotNull(anchor.Rebase(original.Replace("-Name a", "-Name one", StringComparison.Ordinal)));
        Assert.Null(anchor.Rebase(original.Replace("'Get-Process'", "'Get-Item'", StringComparison.Ordinal)));
        Assert.False(anchor.Matches(CommandSignatureDraftAnchor.Create(original, Help(original.LastIndexOf("Get-Process", StringComparison.Ordinal)))));
    }

    private static CommandSignatureHelp Help(int start) => new("Get-Process", "Get-Process", null, [])
        { InvocationStartOffset = start };
}
