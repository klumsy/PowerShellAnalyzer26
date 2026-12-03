using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Tests;

public sealed class WorkspaceSearchPathFilterTests
{
    [Theory]
    [InlineData("*.ps1", "deploy/deep/SETUP.PS1", true)]
    [InlineData("*.ps1", "deploy/deep/SETUP.PSM1", false)]
    [InlineData("src/*.ps1;docs/**/*.md", "src/util/start.ps1", false)]
    [InlineData("src/*.ps1;docs/**/*.md", "docs/index.md", true)]
    [InlineData("src/*.ps1;docs/**/*.md", "docs/help/index.md", true)]
    [InlineData("**/ops/**/step?.ps1", "ops/relay/step1.ps1", true)]
    [InlineData("**/ops/**/step?.ps1", "old/ops/steps/step12.ps1", false)]
    [InlineData("**/ops/**/step?.ps1;!archive/**", "archive/ops/step1.ps1", false)]
    [InlineData("!*.md;!tools/tmp/**", "docs/README.md", false)]
    [InlineData("!*.md;!tools/tmp/**", "tools/archive/test.ps1", true)]
    [InlineData("!*.md;!tools/tmp/**", "TOOLS/tmp/live.ps1", false)]
    [InlineData("src\\**\\init.ps1; *.md", "src/tools/init.ps1", true)]
    [InlineData("report[1].txt", "lib/report[1].txt", true)]
    public void MatchesScopeRelativePathsWithoutCrossingSegmentWildcards(string patterns, string relative, bool expected)
    {
        Assert.True(WorkspaceSearchPathFilter.TryParse(patterns, out var filter, out var error), error);
        Assert.Equal(expected, filter!.IncludesFile(relative));
    }

    [Theory]
    [InlineData("!")]
    [InlineData("..\\*.ps1")]
    [InlineData("scripts/../*.ps1")]
    [InlineData("/scripts/*.ps1")]
    [InlineData("C:\\scripts\\*.ps1")]
    [InlineData("scripts//*.ps1")]
    [InlineData("**.ps1")]
    [InlineData("a;b;c;d;e;f;g;h;i")]
    [InlineData("a\nb")]
    public void RejectsMalformedOrNonrelativePatterns(string patterns)
    {
        Assert.False(WorkspaceSearchPathFilter.TryParse(patterns, out var filter, out var error));
        Assert.Null(filter);
        Assert.NotEmpty(error!);
    }

    [Fact]
    public void PrunesOnlyExclusionsThatCoverEntireSubtrees()
    {
        Assert.True(WorkspaceSearchPathFilter.TryParse("*.ps1;!cache/**;!temp/*.ps1", out var filter, out _));
        Assert.False(filter!.IncludesDirectory("cache"));
        Assert.False(filter.IncludesDirectory("cache/deep"));
        Assert.True(filter.IncludesDirectory("temp/build.ps1"));
        Assert.True(filter.IncludesFile("temp/build.ps1/active.ps1"));
        Assert.True(WorkspaceSearchPathFilter.TryParse("  ; ", out var blank, out _));
        Assert.Null(blank);
    }
}
