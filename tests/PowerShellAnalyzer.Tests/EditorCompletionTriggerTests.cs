using PowerShellAnalyzer.App.Editor;

namespace PowerShellAnalyzer.Tests;

public sealed class EditorCompletionTriggerTests
{
    [Theory]
    [InlineData("# Select-Object @", '{', "}")]
    [InlineData("<# Select-Object @{Name='Label'", ';', "} #>")]
    [InlineData("Write-Output 'Select-Object @", '{', "}'")]
    [InlineData("Write-Output \"Select-Object @{Name='Label'", ';', "}\"")]
    [InlineData("if ($true) ", '{', "}")]
    [InlineData("Get-Date", ';', " Get-Location")]
    [InlineData("Select-Object @{Name = ", ';', "}")]
    [InlineData("Select-Object @{Expression = { Get-Date", ';', " Get-Location } }")]
    [InlineData("Select-Object @{Expression = { Get-Date", ';', "")]
    public void RejectsPunctuationOutsideHashtableKeyBoundaries(string before, char typed, string after)
    {
        Assert.True(EditorCompletionTrigger.IsCandidate(typed));
        Assert.False(EditorCompletionTrigger.IsEligible(before + typed + after, before.Length + 1));
    }
}
