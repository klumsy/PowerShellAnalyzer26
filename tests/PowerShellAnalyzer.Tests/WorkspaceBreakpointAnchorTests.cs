using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.Tests;

public sealed class WorkspaceBreakpointAnchorTests
{
    [Fact]
    public void RestoresAnIdenticalFileAtTheExactLineEvenWhenTheStatementRepeats()
    {
        const string text = "'before'\n'item'\n'item'\n'after'";
        var anchor = Assert.IsType<PowerShellAnalyzer.Application.Models.SavedBreakpointAnchor>(WorkspaceBreakpointAnchor.Capture(text, 3));
        Assert.Equal(3, WorkspaceBreakpointAnchor.Resolve(text, 3, anchor));
        Assert.Null(WorkspaceBreakpointAnchor.Resolve(text, 1, anchor));
        Assert.True(new WorkspaceBreakpointAnchor(text).MatchesExactSource(3, anchor));
        Assert.False(new WorkspaceBreakpointAnchor(text).MatchesExactSource(1, anchor));
    }

    [Fact]
    public void RelocatesAUniqueStatementOrOneWithUniqueSurroundingLines()
    {
        const string text = "'before'\n'item'\n'after'";
        var anchor = WorkspaceBreakpointAnchor.Capture(text, 2)!;
        Assert.Equal(3, WorkspaceBreakpointAnchor.Resolve("# inserted\n" + text, 2, anchor));
        Assert.Equal(4, WorkspaceBreakpointAnchor.Resolve("'item'\n\n" + text, 2, anchor));
        Assert.False(new WorkspaceBreakpointAnchor("# inserted\n" + text).MatchesExactSource(3, anchor));
        Assert.False(new WorkspaceBreakpointAnchor(text + "\n# edited").MatchesExactSource(2, anchor));
    }

    [Fact]
    public void RefusesDeletedBlankOrAmbiguousStatements()
    {
        const string text = "'before'\n'item'\n'after'";
        var anchor = WorkspaceBreakpointAnchor.Capture(text, 2)!;
        Assert.Null(WorkspaceBreakpointAnchor.Resolve(text.Replace("'item'", "'new'"), 2, anchor));
        Assert.Null(WorkspaceBreakpointAnchor.Resolve(text + "\n\n" + text, 2, anchor));
        Assert.Null(WorkspaceBreakpointAnchor.Capture("'before'\n \n'after'", 2));
    }
}
