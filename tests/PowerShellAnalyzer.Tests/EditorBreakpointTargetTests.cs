using PowerShellAnalyzer.App.Editor;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Tests;

public sealed class EditorBreakpointTargetTests
{
    [Theory]
    [InlineData("Get-I|tem -Name item", BreakpointKind.Command, "Get-Item")]
    [InlineData("Get-Item| -Name item", BreakpointKind.Command, "Get-Item")]
    [InlineData("Get-Item|", BreakpointKind.Command, "Get-Item")]
    [InlineData("Get-Item|\nWrite-Output", BreakpointKind.Command, "Get-Item")]
    [InlineData("& 'Get-I|tem' item", BreakpointKind.Command, "Get-Item")]
    [InlineData("& \"Get-I|tem\" item", BreakpointKind.Command, "Get-Item")]
    [InlineData("& { Microsoft.PowerShell.Management\\Get-I|tem item }", BreakpointKind.Command, "Microsoft.PowerShell.Management\\Get-Item")]
    [InlineData("|? { $_ }", BreakpointKind.Command, "`?")]
    [InlineData("$it|em = 1", BreakpointKind.Variable, "item")]
    [InlineData("Write-Output $global:ite|m", BreakpointKind.Variable, "item")]
    [InlineData("Write-Output ${global:long na|me}", BreakpointKind.Variable, "${long name}")]
    [InlineData("Write-Output ${long na|me}", BreakpointKind.Variable, "${long name}")]
    [InlineData("Write-Output ${script:long`} ``na|me}", BreakpointKind.Variable, "${long`} ``name}")]
    [InlineData("Write-Output $variable:i|tem", BreakpointKind.Variable, "item")]
    [InlineData("Write-Output @arg|s", BreakpointKind.Variable, "args")]
    [InlineData("& $com|mand", BreakpointKind.Variable, "command")]
    public void ResolvesLiteralCommandAndVariableTokens(string source, BreakpointKind kind, string target)
    {
        Assert.Equal(new EditorBreakpointTarget(kind, target), Resolve(source));
    }

    [Theory]
    [InlineData("# Get-I|tem $item")]
    [InlineData("<# Get-Item $it|em #>")]
    [InlineData("Get-Item -Na|me item")]
    [InlineData("Get-Item   | item")]
    [InlineData("Write-Output Get-I|tem")]
    [InlineData("Write-Output '$it|em'")]
    [InlineData("Write-Output \"$it|em\"")]
    [InlineData("Write-Output \"$(Get-I|tem)\"")]
    [InlineData("Write-Output @\"\n$it|em\n\"@")]
    [InlineData("Write-Output $env:PA|TH")]
    [InlineData("Write-Output ${script:a:|b}")]
    [InlineData("& \"Get-$na|me\"")]
    [InlineData("& (Get-Command Get-I|tem)")]
    public void RejectsCommentsArgumentsInterpolationAndProviderPaths(string source)
    {
        Assert.Null(Resolve(source));
    }

    [Fact]
    public void PointerRequiresAnActualTokenRatherThanAnAdjacentCaretBoundary()
    {
        Assert.Null(Resolve("Get-Item| -Name item", atCaret: false));
        Assert.Null(Resolve("Get-Item|", atCaret: false));
        Assert.Equal(new EditorBreakpointTarget(BreakpointKind.Command, "Get-Item"), Resolve("Get-I|tem", atCaret: false));
    }

    private static EditorBreakpointTarget? Resolve(string source, bool atCaret = true)
    {
        var offset = source.IndexOf('|');
        return EditorBreakpointTarget.Resolve(source.Remove(offset, 1), offset, atCaret);
    }
}
