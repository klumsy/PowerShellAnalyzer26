using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.Tests;

public sealed class CommandPaletteTests
{
    [Fact]
    public void FindsCommandsByTitleCategoryReorderedTermsAndInitials()
    {
        var view = new CommandPaletteViewModel([
            Command("save", "File", "Save"), Command("all", "File", "Save All"),
            Command("csv", "Results", "Export Grouped Results as CSV..."),
            Command("sum", "Results", "Summarize Grouped Results..."),
            Command("quick", "Workspace", "Quick Open...", "go to file")
        ], new Dictionary<string, long> { ["all"] = 42 });

        Assert.Equal("all", view.Selected!.Action.Id);
        view.Query = "  sAvE  ";
        Assert.Equal(new[] { "save", "all" }, view.Matches.Select(item => item.Action.Id));
        view.Query = "csv exp";
        Assert.Equal("csv", Assert.Single(view.Matches).Action.Id);
        view.Query = "sgr";
        Assert.Equal("sum", Assert.Single(view.Matches).Action.Id);
        view.Query = "workspace go file";
        Assert.Equal("quick", Assert.Single(view.Matches).Action.Id);
        view.Query = "PsaNoSuchAction";
        Assert.Empty(view.Matches);
        Assert.Null(view.Selected);
        Assert.False(view.CanRun);
        Assert.Contains("No commands", view.Status);
    }

    [Fact]
    public void SelectionRetestsAvailabilityAndDoesNotDispatchAnActionOnItsOwn()
    {
        var available = true;
        var calls = 0;
        var action = new PaletteAction("write", "File", "Save", "Ctrl+S", "", () => available, () => calls++);
        var palette = new CommandPaletteViewModel([action], new Dictionary<string, long>());
        Assert.True(palette.CanRun);
        available = false;
        Assert.Null(palette.ResolveSelected());
        Assert.False(palette.CanRun);
        Assert.Contains("unavailable", palette.Status);

        available = true;
        Assert.Null(palette.ResolveSelected());
        Assert.True(palette.CanRun);
        Assert.Same(action, palette.ResolveSelected());
        Assert.Equal(0, calls);
    }

    private static PaletteAction Command(string id, string group, string title, string keywords = "") =>
        new(id, group, title, "", keywords, () => true, () => { });
}
