using PowerShellAnalyzer.App.Editor;

namespace PowerShellAnalyzer.Tests;

public sealed class ContextHelpSourceTests
{
    [Theory]
    [InlineData("Get-Process -Na^me pwsh", null, "Get-Process")]
    [InlineData("Get-Item . | Select-Object -Expa^ndProperty Name", null, "Select-Object")]
    [InlineData("Microsoft.PowerShell.Management\\Get-Item^ .", null, "Microsoft.PowerShell.Management\\Get-Item")]
    [InlineData("Write-Output $(Get-Date -Fo^rmat o)", null, "Get-Date")]
    [InlineData("& 'Test-Module\\Get-Report' -Fo^rmat Text", null, "Test-Module\\Get-Report")]
    [InlineData("gci^", null, "gci")]
    [InlineData("?^ { $_ }", null, "?")]
    [InlineData("about_If^", null, "about_If")]
    [InlineData("Get-Item^ .", " about_Profiles ", "about_Profiles")]
    [InlineData("Get-Item -Pa^th .", "-Path .", "Get-Item")]
    [InlineData("# Get-Pro^cess", null, null)]
    [InlineData("Get-Item . # Get-Pro^cess", null, null)]
    [InlineData("$a = 'Get-Pro^cess'", null, null)]
    [InlineData("& $comm^and", null, null)]
    [InlineData(".\\sample^.ps1", null, null)]
    [InlineData("if^ ($true) { 1 }", null, null)]
    public void ResolvesTheInnermostOwningCommand(string marked, string? selection, string? expected)
    {
        var caret = marked.IndexOf('^');
        var text = marked.Remove(caret, 1);
        Assert.Equal(expected, new ContextHelpSource(text, caret, selection).Resolve());
    }
}
