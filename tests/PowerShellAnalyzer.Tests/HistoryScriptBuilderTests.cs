using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class HistoryScriptBuilderTests
{
    [Fact]
    public async Task RetainsRawMultilineCommandsInOriginalOrderAcrossFiltersAndExcludesDebuggerEntries()
    {
        await using var session = new PowerShellSession("history-script");
        var runspace = new RunspaceTabViewModel("Workbench", session);
        const string first = "$name = 'North'  ";
        const string last = "[pscustomobject]@{\r\n  Name = $name\r\n}";
        runspace.AddCommandToHistory(first);
        runspace.AddCommandToHistory("'private frame'", isDebugger: true);
        runspace.AddCommandToHistory(last);
        var builder = new HistoryScriptBuilderViewModel(runspace);
        Assert.False(builder.CanCreate);
        Assert.Equal([first, last], builder.VisibleRows.Select(row => row.Text).ToArray());
        builder.VisibleRows[1].Included = true;
        builder.Query = "noRtH";
        Assert.Single(builder.VisibleRows).Included = true;
        Assert.Equal(first + Environment.NewLine + Environment.NewLine + last + Environment.NewLine, builder.Draft);
        Assert.True(builder.CanCreate);
    }

    [Fact]
    public async Task RefusesOversizePreviewWithoutTruncatingAnySelectedCommand()
    {
        await using var session = new PowerShellSession("history-script-limit");
        var runspace = new RunspaceTabViewModel("Workbench", session);
        runspace.AddCommandToHistory("7");
        runspace.AddCommandToHistory(new string('x', 128 * 1024));
        var builder = new HistoryScriptBuilderViewModel(runspace);
        builder.VisibleRows[0].Included = true;
        builder.VisibleRows[1].Included = true;
        Assert.False(builder.CanCreate);
        Assert.Empty(builder.Draft);
        Assert.Contains("exceeds", builder.Status);
        builder.VisibleRows[1].Included = false;
        Assert.Equal("7" + Environment.NewLine, builder.Draft);
    }
}
