using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Tests;

public sealed class ExplorerGitChangesViewModelTests
{
    [Fact]
    public void FiltersBothStatesAndKeepsTheExactWorkingCopyWhenAStagedDeletionSharesItsPath()
    {
        var model = new ExplorerGitChangesViewModel("/workspace", canReadFiles: true);
        var staged = new WorkspaceGitEntry("relay.ps1", 'D', ' ');
        var untracked = new WorkspaceGitEntry("relay.ps1", '?', '?');
        var renamed = new WorkspaceGitEntry("renamed.ps1", 'R', 'M', "previous.ps1");
        var conflict = new WorkspaceGitEntry("conflict.ps1", 'U', 'U');
        var status = new WorkspaceGitStatus(model.Folder, "", new string('a', 40), [staged, untracked, renamed, conflict]);
        model.Publish(status, "4 changed paths.");
        model.Selected = untracked;
        Assert.True(model.CanCompare);
        Assert.True(model.CanReveal);
        model.Publish(status with { Entries = [staged with { }, untracked with { }, renamed with { }, conflict with { }] },
            "4 changed paths.");
        Assert.True(model.Selected!.IsUntracked);
        model.Filter = model.Filters.Single(filter => filter.Title == "Staged");
        Assert.Equal([staged, renamed], model.Rows);
        model.Selected = staged;
        Assert.False(model.CanCompare);
        Assert.False(model.CanReveal);
        Assert.Contains("untracked entry", model.SelectedDetail);
        model.Filter = model.Filters.Single(filter => filter.Title == "Working tree");
        Assert.Equal(renamed, Assert.Single(model.Rows));
        model.Query = "previous";
        Assert.Equal(renamed, Assert.Single(model.Rows));
        model.Filter = model.Filters.Single(filter => filter.Title == "Conflicts");
        model.Query = "";
        Assert.Equal(conflict, Assert.Single(model.Rows));
        model.Publish(new(model.Folder, "", null, [], "Git read failed."), "Git read failed.");
        Assert.Empty(model.Rows);
        Assert.Equal("Git read failed.", model.Summary);
        Assert.False(model.CanCompare);
    }
}
