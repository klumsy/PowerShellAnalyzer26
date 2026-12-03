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

    [Theory]
    [InlineData("Get-Process -Na^me pwsh", null, "Get-Process", "Name")]
    [InlineData("Get-Item -lp^ .", null, "Get-Item", "lp")]
    [InlineData("Write-Output $(Get-Date -Fo^rmat o)", null, "Get-Date", "Format")]
    [InlineData("Get-Item -Pa^th:.", null, "Get-Item", "Path")]
    [InlineData("Get-Item -Path:'fi^le'", null, "Get-Item", null)]
    [InlineData("Get-Item '-Pa^th'", null, "Get-Item", null)]
    [InlineData("Get-Item -Path . # -Pa^th", null, null, null)]
    [InlineData("Get-Item -Pa^th .", "about_Providers", "about_Providers", null)]
    public void FindsOnlyTheFlagAtTheCaret(string marked, string? selection, string? query, string? parameter)
    {
        var caret = marked.IndexOf('^');
        var target = new ContextHelpSource(marked.Remove(caret, 1), caret, selection).ResolveTarget();
        Assert.Equal(query, target?.Query);
        Assert.Equal(parameter, target?.ParameterName);
    }
}
