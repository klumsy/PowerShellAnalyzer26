using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class CommandHistoryTests
{
    [Fact]
    public async Task BrowsingRestoresTheDraftAndRetainsAnEditToRecalledText()
    {
        await using var session = new PowerShellSession("history-navigation");
        var runspace = new RunspaceTabViewModel("History", session);
        runspace.AddCommandToHistory("'older'");
        runspace.AddCommandToHistory("'newer'");
        runspace.CommandText = "Get-Date -Format";
        runspace.CommandCaretIndex = 8;

        Assert.False(runspace.TryMoveHistory(1));
        Assert.True(runspace.TryMoveHistory(-1));
        Assert.Equal("'newer'", runspace.CommandText);
        Assert.Equal("'newer'".Length, runspace.CommandCaretIndex);
        Assert.True(runspace.TryMoveHistory(-1));
        Assert.Equal("'older'", runspace.CommandText);
        Assert.True(runspace.TryMoveHistory(1));
        Assert.True(runspace.TryMoveHistory(1));
        Assert.Equal("Get-Date -Format", runspace.CommandText);
        Assert.Equal(8, runspace.CommandCaretIndex);

        Assert.True(runspace.TryRecallCommand(runspace.CaptureCommandHistory()[0]));
        runspace.CommandText = "'newer, edited'";
        runspace.CommandCaretIndex = 6;
        Assert.False(runspace.TryMoveHistory(1));
        Assert.True(runspace.TryMoveHistory(-1));
        Assert.True(runspace.TryMoveHistory(1));
        Assert.Equal("'newer, edited'", runspace.CommandText);
        Assert.Equal(6, runspace.CommandCaretIndex);
    }

    [Fact]
    public async Task BoundsHistoryAndKeepsTextAndSourceExact()
    {
        await using var session = new PowerShellSession("history-limit");
        var runspace = new RunspaceTabViewModel("History", session);
        const string multiLine = "  Get-Date |\r\n    Out-String  ";
        runspace.AddCommandToHistory(multiLine);
        runspace.AddCommandToHistory(multiLine);
        runspace.AddCommandToHistory(multiLine, isDebugger: true);
        var original = runspace.CaptureCommandHistory();
        Assert.Collection(original,
            entry => { Assert.Equal(multiLine, entry.Text); Assert.True(entry.IsDebugger); },
            entry => { Assert.Equal(multiLine, entry.Text); Assert.False(entry.IsDebugger); });
        for (var index = 0; index < RunspaceTabViewModel.CommandHistoryLimit; index++)
            runspace.AddCommandToHistory($"Write-Output {index}");
        Assert.Equal(RunspaceTabViewModel.CommandHistoryLimit, runspace.CaptureCommandHistory().Count);
        Assert.False(runspace.TryRecallCommand(original[0]));
        Assert.Equal("Write-Output 499", runspace.CaptureCommandHistory()[0].Text);
        runspace.AddCommandToHistory(new string('x', RunspaceTabViewModel.CommandHistoryCharacterLimit));
        Assert.Single(runspace.CaptureCommandHistory());
        runspace.AddCommandToHistory(new string('x', RunspaceTabViewModel.CommandHistoryCharacterLimit + 1));
        Assert.Equal(RunspaceTabViewModel.CommandHistoryCharacterLimit, Assert.Single(runspace.CaptureCommandHistory()).Text.Length);
    }
}
