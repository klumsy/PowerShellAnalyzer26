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

    [Theory]
    [InlineData(":outer while (1) { break ^ }", true)]
    [InlineData(":outer while (1) { :inner while (1) { continue ^ } }", true)]
    [InlineData(":outer while (1) { while (1) { break ^ } }", true)]
    [InlineData(":outer do { CONTINUE ^ } while (1)", true)]
    [InlineData(":outer foreach ($item in 1,2) { if ($item) {break ^} }", true)]
    [InlineData("function Test-Loop { :outer while (1) { break ^ } }", true)]
    [InlineData("using namespace System\n:outer while (1) { break ^ }", true)]
    [InlineData(":outer while (1) { if (1) { continue ^", true)]
    [InlineData("while (1) { continue ^ }", false)]
    [InlineData(":outer while (1) {}\nbreak ^", false)]
    [InlineData(":outer while (1) { & { break ^ } }", false)]
    [InlineData(":outer while (1) { function Test-Loop { continue ^ } }", false)]
    [InlineData(":outer while (1) { trap { break ^ } }", false)]
    [InlineData(":outer while ($(break ^)) {}", false)]
    [InlineData(":target switch (1) { 1 { break ^ } }", false)]
    [InlineData(":outer while (1) { # break ^\n}", false)]
    [InlineData(":outer while (1) { <# continue ^ #> }", false)]
    [InlineData(":outer while (1) { 'break ^' }", false)]
    [InlineData(":outer while (1) { \"$( :inner while (1) { break ^ })\" }", false)]
    [InlineData(":outer while (1) { break ^outer }", false)]
    [InlineData(":outer while (1) { break $target ^ }", false)]
    [InlineData(":outer while (1) { continue  ^ }", false)]
    [InlineData("using <# separator #> module './not-loaded.psm1'\n:outer while (1) { break ^ }", false)]
    [InlineData("using assembly './not-loaded.dll'\n:outer while (1) { break ^ }", false)]
    [InlineData("[System.Int32, PsaAbsentAssembly]\n:outer while (1) { continue ^ }", false)]
    [InlineData("#requires -Modules PsaAbsentModule\n:outer while (1) { break ^ }", false)]
    public void TriggersOnlyOnTheFirstSpaceOfAProvenLoopLabelSlot(string marked, bool expected)
    {
        var caret = marked.IndexOf('^');
        Assert.Equal(' ', marked[caret - 1]);
        Assert.Equal(expected, EditorCompletionTrigger.IsEligible(marked.Remove(caret, 1), caret));
    }
}
