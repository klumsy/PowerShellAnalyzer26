using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Tests;

public sealed class ReplHistorySearchTests
{
    [Fact]
    public void MatchingKeepsLivePriorityAndExactTextWithoutShowingDebuggerEntries()
    {
        var live = new CommandHistoryEntry("Get-Item 'Report'\r\n# recent", false);
        var duplicate = new CommandHistoryEntry(live.Text, false);
        var debugger = new CommandHistoryEntry("Get-Item 'Report' # debugger", true);
        var saved = new SavedReplCommand("gci 'Report'", "Other runspace");
        var search = new ReplHistorySearchViewModel([live, duplicate, debugger], [new(live.Text, "Other runspace"), saved]);

        search.Find("rEpOrT");
        Assert.Equal("1 of 2", search.Position);
        Assert.Same(live, search.Selected);
        Assert.Equal(live.Text, search.Preview);
        search.Move(-1);
        Assert.Same(live, search.Selected);
        search.Move(1);
        search.Move(1);
        Assert.Equal("2 of 2", search.Position);
        Assert.Same(saved, search.Selected!.Saved);
        search.Find("# debugger");
        Assert.Null(search.Selected);
        Assert.Equal("No matches", search.Position);
    }

    [Fact]
    public void APreviewLimitCannotTruncateTheTextThatWillBeRecalled()
    {
        var command = new CommandHistoryEntry("# " + new string('a', 700) + " tail", false);
        var search = new ReplHistorySearchViewModel([command], []);
        search.Find("tail");
        Assert.EndsWith("...", search.Preview);
        Assert.DoesNotContain("tail", search.Preview);
        Assert.Equal(command.Text, search.Selected!.Text);
        search.Find("missing");
        search.Move(1);
        Assert.Equal(string.Empty, search.Preview);
        Assert.Equal("No command history yet", new ReplHistorySearchViewModel([], []).Position);
    }
}
