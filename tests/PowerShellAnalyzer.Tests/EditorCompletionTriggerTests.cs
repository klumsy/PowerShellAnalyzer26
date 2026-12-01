using PowerShellAnalyzer.App.Editor;

namespace PowerShellAnalyzer.Tests;

public sealed class EditorCompletionTriggerTests
{
    [Theory]
    [InlineData("Get-Command -CommandType '^", true)]
    [InlineData("Get-Command -CommandType:'^' -Name Get-Item", true)]
    [InlineData("Get-Command \"^\" # keep", true)]
    [InlineData("Get-Item -LiteralPath \"^\" | Get-Member", true)]
    [InlineData("Get-Command -CommandType '^ -Name Get-Item", false)]
    [InlineData("Get-Command -CommandType '^Alias'", false)]
    [InlineData("Get-Command -CommandType 'Alias'^", false)]
    [InlineData("Get-Command -CommandType 'Al'^'ias'", false)]
    [InlineData("Get-Command -CommandType Alias,'^'", false)]
    [InlineData("Get-Command @splat -CommandType '^'", false)]
    [InlineData("& $name -CommandType '^'", false)]
    [InlineData("$value = '^'", false)]
    [InlineData("# Get-Command -CommandType '^", false)]
    [InlineData("Write-Output \"Get-Command -CommandType '^'\"", false)]
    [InlineData("Write-Output \"$(Get-Command -CommandType '^')\"", false)]
    [InlineData("using module './not-loaded.psm1'\nGet-Command -CommandType '^'", false)]
    [InlineData("using assembly './not-loaded.dll'\nGet-Command -CommandType '^'", false)]
    [InlineData("#requires -Modules NotLoaded\nGet-Command -CommandType '^'", false)]
    public void OpeningQuoteRequiresAnEmptyLiteralCommandArgument(string marked, bool expected)
    {
        var caret = marked.IndexOf('^');
        Assert.True(EditorCompletionTrigger.IsCandidate(marked[caret - 1]));
        Assert.Equal(expected, EditorCompletionTrigger.IsEligible(marked.Remove(caret, 1), caret));
    }

    [Theory]
    [InlineData("& '^", true)]
    [InlineData(". \"^", true)]
    [InlineData("& '^' -Verbose | Out-String # keep", true)]
    [InlineData(". \"^\" # keep", true)]
    [InlineData("1 | & '^'; Get-Date", true)]
    [InlineData("& '^'existing", false)]
    [InlineData("& '^' -Verbose -Name", true)]
    [InlineData("& '^ -Verbose", false)]
    [InlineData("& '^already_here.ps1'", false)]
    [InlineData("& $script '^'", false)]
    [InlineData(". $script \"^\"", false)]
    [InlineData("Write-Output \"& '^'\"", false)]
    [InlineData("Write-Output \"$(. '^')\"", false)]
    [InlineData("# & '^'", false)]
    [InlineData("using module './never-discover.psm1'\n& '^'", false)]
    [InlineData("#requires -Modules NeverDiscover\n. \"^\"", false)]
    public void OpeningQuoteCanTargetAProvedCallOrDotSource(string marked, bool expected)
    {
        var caret = marked.IndexOf('^');
        Assert.Equal(expected, EditorCompletionTrigger.IsEligible(marked.Remove(caret, 1), caret));
    }

    [Theory]
    [InlineData("$map[^", true)]
    [InlineData("${station data}[^] | Out-Null # keep", true)]
    [InlineData("Write-Output $script:map[^ ]", true)]
    [InlineData("$value = $map[^]", true)]
    [InlineData("$map[^'existing']", false)]
    [InlineData("$map[^ 1]", false)]
    [InlineData("$map[^, 1]", false)]
    [InlineData("$map [^]", false)]
    [InlineData("$map.Property[^]", false)]
    [InlineData("$map['nested'][^]", false)]
    [InlineData("(Get-Map)[^]", false)]
    [InlineData("${map}?[^]", true)]
    [InlineData("${map}?[^'existing']", false)]
    [InlineData("$map.Property?[^]", false)]
    [InlineData("$env:PATH[^]", false)]
    [InlineData("[System.Collections.Generic.List[^]]", false)]
    [InlineData("Write-Output '$map[^]'", false)]
    [InlineData("Write-Output \"$($map[^])\"", false)]
    [InlineData("# $map[^]", false)]
    [InlineData("using module './not-loaded.psm1'\n$map[^]", false)]
    [InlineData("#requires -Modules NotLoaded\n$map[^]", false)]
    public void OpeningBracketOffersOnlyAnEmptyDirectVariableIndex(string marked, bool expected)
    {
        var caret = marked.IndexOf('^');
        Assert.True(EditorCompletionTrigger.IsCandidate(marked[caret - 1]));
        Assert.Equal(expected, EditorCompletionTrigger.IsEligible(marked.Remove(caret, 1), caret));
    }

    [Theory]
    [InlineData("Get-Item -LiteralPath README.md, ./scripts/^, ./LICENSE # keep", true)]
    [InlineData("Get-Item -Path './first.txt','./files/^' | Out-Null", true)]
    [InlineData("Get-Item -Path:./first.txt,.\\files\\^ # keep", true)]
    [InlineData("Get-Item -Path './first.txt','./files/^already.txt'", false)]
    [InlineData("Get-Item -Path './first.txt',\"$HOME/files/^\"", false)]
    [InlineData("$paths = 'first.txt','./files/^'", false)]
    [InlineData("Get-Item -Path first.txt, ./files/^,", false)]
    [InlineData("& $command -Path first.txt, ./files/^", false)]
    [InlineData("Get-Item @splat -Path first.txt, ./files/^", false)]
    [InlineData("using <# skip #> module './absent.psm1'\nGet-Item -Path first.txt, ./files/^", false)]
    public void TriggersSlashAtTheEndOfALiteralCommandArrayItem(string marked, bool expected)
    {
        var caret = marked.IndexOf('^');
        Assert.True(EditorCompletionTrigger.IsCandidate(marked[caret - 1]));
        Assert.Equal(expected, EditorCompletionTrigger.IsEligible(marked.Remove(caret, 1), caret));
    }

    [Theory]
    [InlineData("Get-Item -Path @('./files/^')", true)]
    [InlineData("Get-Item -Path:@(\".\\files\\^\")", true)]
    [InlineData("Get-Item -Path @('first.txt',\"./files/^\",'last.txt') | Out-Null", true)]
    [InlineData("Get-Item -Path:@('.\\files\\^','last.txt') # keep", true)]
    [InlineData("Get-Item -Path @('first.txt','./files/^')", true)]
    [InlineData("Get-Item -Path @('./files/^already.txt')", false)]
    [InlineData("Get-Item -Path:@('first.txt',\".\\files\\^already.txt\")", false)]
    [InlineData("Get-Item -Path @(\"$HOME/files/^\")", false)]
    [InlineData("Get-Item -Path @($other,'./files/^')", false)]
    [InlineData("Get-Item -Path:@('./files/^',\"$HOME/other.txt\")", false)]
    [InlineData("Get-Item -Path @('./files/^',42)", false)]
    [InlineData("$paths = @('./files/^')", false)]
    [InlineData("Get-Item -Path @($paths = './files/^')", false)]
    [InlineData("Get-Item -Path @('./files/^'; 'last.txt')", false)]
    [InlineData("Get-Item -Path @('./files/^' | Out-String)", false)]
    [InlineData("Get-Item -Path @('./files/^' + 'last.txt')", false)]
    [InlineData("Get-Item -Path @(('./files/^'))", false)]
    [InlineData("Get-Item -Path @(@('./files/^'))", false)]
    [InlineData("Get-Item -Path @('./files/^', @('last.txt'))", false)]
    [InlineData("Get-Item -Path @('./files/^',)", false)]
    [InlineData("& $command -Path @('./files/^')", false)]
    [InlineData("Get-Item @splat -Path:@('./files/^')", false)]
    [InlineData("using <# guard #> module './not-loaded.psm1'\nGet-Item -Path @('./files/^')", false)]
    [InlineData("using assembly './not-loaded.dll'\nGet-Item -Path @('./files/^')", false)]
    [InlineData("[System.Int32, PsaAbsentAssembly]\nGet-Item -Path @('./files/^')", false)]
    [InlineData("#requires -Modules PsaAbsentModule\nGet-Item -Path @('./files/^')", false)]
    public void TriggersSlashOnlyForALiteralPathInADirectCommandArrayExpression(string marked, bool expected)
    {
        var caret = marked.IndexOf('^');
        Assert.True(EditorCompletionTrigger.IsCandidate(marked[caret - 1]));
        Assert.Equal(expected, EditorCompletionTrigger.IsEligible(marked.Remove(caret, 1), caret));
    }

    [Theory]
    [InlineData("Get-Date >^", true)]
    [InlineData("Get-Date 2>>^ | Out-Null", true)]
    [InlineData("Get-Date *> ^ # keep", true)]
    [InlineData("& { Get-Date 2>^ }", true)]
    [InlineData("Get-Date 2>> ./logs/^ # keep", true)]
    [InlineData("Get-Date 2>> './logs/^' # keep", true)]
    [InlineData("Get-Date 2>> \"./logs/^\" # keep", true)]
    [InlineData("Get-Date 2>^&1", false)]
    [InlineData("Get-Date 2>^&", false)]
    [InlineData("Get-Date 2>^> output.log", false)]
    [InlineData("Get-Date 2>^ output.log", false)]
    [InlineData("Get-Date 2> ^output.log", false)]
    [InlineData("Get-Date 2>> ./logs/^existing.log", false)]
    [InlineData("Get-Date 2>  ^ # keep", false)]
    [InlineData("Get-Date 2>^# keep", false)]
    [InlineData("Get-Date 2>> \"$HOME/logs/^\"", false)]
    [InlineData("Write-Output \"$(Get-Date 2>^) \"", false)]
    [InlineData("Write-Output 'Get-Date 2>^'", false)]
    [InlineData("# Get-Date 2>^", false)]
    [InlineData("using <# guard #> module './not-loaded.psm1'\nGet-Date 2>^", false)]
    [InlineData("using assembly './not-loaded.dll'\nGet-Date 2>^", false)]
    [InlineData("[System.Int32, PsaAbsentAssembly]\nGet-Date 2>^", false)]
    [InlineData("#requires -Modules PsaAbsentModule\nGet-Date 2>^", false)]
    public void TriggersOnlyOnAProvenLiteralFileRedirectionTarget(string marked, bool expected)
    {
        var caret = marked.IndexOf('^');
        Assert.True(EditorCompletionTrigger.IsCandidate(marked[caret - 1]));
        Assert.Equal(expected, EditorCompletionTrigger.IsEligible(marked.Remove(caret, 1), caret));
    }

    [Theory]
    [InlineData("Get-Command -CommandType ^ -Name Get-Item | Out-String", true)]
    [InlineData("Get-Command -Name Get-Item -CommandType ^\t-Module:Example", true)]
    [InlineData("Get-Command -CommandType ^-Name Get-Item", false)]
    [InlineData("Get-Command -CommandType  ^ -Name Get-Item", false)]
    [InlineData("Get-Command -CommandType ^ Cmdlet -Name Get-Item", false)]
    [InlineData("Get-Command -CommandType: ^ -Name Get-Item", false)]
    [InlineData("Get-Command -CommandType ^ <# keep #> -Name Get-Item", false)]
    [InlineData("Get-Command -CommandType ^ `\n -Name Get-Item", false)]
    [InlineData("Write-Output '-CommandType ^ -Name Get-Item'", false)]
    public void OpensValuesOnlyAtAnEmptySlotBeforeASeparateNamedParameter(string marked, bool expected)
    {
        var caret = marked.IndexOf('^');
        Assert.Equal(' ', marked[caret - 1]);
        Assert.Equal(expected, EditorCompletionTrigger.IsEligible(marked.Remove(caret, 1), caret));
    }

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

    [Theory]
    [InlineData("Get-ChildItem | Select-Object -Property Name,^ | Out-String", true)]
    [InlineData("Get-Command -CommandType Alias,^", true)]
    [InlineData("Get-Command -CommandType:Alias,^", true)]
    [InlineData("Select-Object 'Name',Id,^ # keep", true)]
    [InlineData("function Outer { Select-Object -Property Name,^ }", true)]
    [InlineData("Select-Object -Property Name,^Id", false)]
    [InlineData("Select-Object -Property Name,^ -Unique", false)]
    [InlineData("Select-Object -Property Name,^,", false)]
    [InlineData("Select-Object -Property $names,^", false)]
    [InlineData("Select-Object @splat -Property Name,^", false)]
    [InlineData("Select-Object -Property (Get-Item .),^", false)]
    [InlineData("Select-Object -Property @{ Name='Test' },^", false)]
    [InlineData("Select-Object -Property 'Name,^Id'", false)]
    [InlineData("Write-Output \"$(Select-Object -Property Name,^)\"", false)]
    [InlineData("Select-Object # -Property Name,^", false)]
    [InlineData("$names = 'Name',^", false)]
    [InlineData("Write-Output @(1,^)", false)]
    [InlineData("[System.ValueTuple[int,^int]]", false)]
    [InlineData("& $command -Property Name,^", false)]
    [InlineData("function Invoke-Draft { param([ValidateSet([PsaValueGenerator])][string[]]$Mode) }\nInvoke-Draft -Mode Alpha,^", false)]
    [InlineData("Invoke-Draft -Mode Alpha,^; function script:Invoke-Draft { param([string[]]$Mode) }", false)]
    [InlineData("using <# guard #> module './not-loaded.psm1'\nSelect-Object -Property Name,^", false)]
    [InlineData("[System.Int32, PsaAbsentAssembly]\nSelect-Object -Property Name,^", false)]
    [InlineData("#requires -Modules PsaAbsentModule\nSelect-Object -Property Name,^", false)]
    public void TriggersCommaOnlyForAnEmptyLiteralCommandArraySlot(string marked, bool expected)
    {
        var caret = marked.IndexOf('^');
        Assert.True(EditorCompletionTrigger.IsCandidate(','));
        Assert.Equal(expected, EditorCompletionTrigger.IsEligible(marked.Remove(caret, 1), caret));
    }

    [Theory]
    [InlineData("Get-Date | Select-Object -Property Day, ^ | Out-Null", true)]
    [InlineData("Get-Command -CommandType:Alias, ^", true)]
    [InlineData("Select-Object -Property 'Name',Id, ^# keep", true)]
    [InlineData("function Outer { Select-Object -Property Name, ^ }", true)]
    [InlineData("Select-Object -Property Name,  ^", false)]
    [InlineData("Select-Object -Property Name, ^Id", false)]
    [InlineData("Select-Object -Property Name, ^ -Unique", false)]
    [InlineData("Select-Object -Property Name, ^ # keep\nId", false)]
    [InlineData("Select-Object -Property $names, ^", false)]
    [InlineData("Select-Object @splat -Property Name, ^", false)]
    [InlineData("Select-Object -Property 'Name, ^Id'", false)]
    [InlineData("# Select-Object -Property Name, ^", false)]
    [InlineData("Write-Output \"$(Select-Object -Property Name, ^)\"", false)]
    [InlineData("$names = 'Name', ^", false)]
    [InlineData("Write-Output @(1, ^)", false)]
    [InlineData("& $command -Property Name, ^", false)]
    [InlineData("Write-Output 'first', ^; function script:Write-Output {}", false)]
    [InlineData("using <# guard #> module './not-loaded.psm1'\nSelect-Object -Property Name, ^", false)]
    [InlineData("[System.Int32, PsaAbsentAssembly]\nSelect-Object -Property Name, ^", false)]
    [InlineData("#requires -Modules PsaAbsentModule\nSelect-Object -Property Name, ^", false)]
    public void TriggersTheFirstSpaceAfterAProvenEmptyLiteralCommandArrayComma(string marked, bool expected)
    {
        var caret = marked.IndexOf('^');
        Assert.Equal(' ', marked[caret - 1]);
        Assert.Equal(expected, EditorCompletionTrigger.IsEligible(marked.Remove(caret, 1), caret));
    }

    [Theory]
    [InlineData("[datetime]^", true)]
    [InlineData("$value = [datetime]^ | Get-Member", true)]
    [InlineData("Write-Output ([datetime]^)", true)]
    [InlineData("[int[]]^ # keep", true)]
    [InlineData("[System.Collections.Generic.List[int]]^", true)]
    [InlineData("[int[]^]", false)]
    [InlineData("[System.Collections.Generic.List[int]^]", false)]
    [InlineData("[datetime]^::Now", false)]
    [InlineData("[datetime]^  ::Now", false)]
    [InlineData("[datetime]^.Name", false)]
    [InlineData("[datetime]^# not separated", false)]
    [InlineData("[datetime]^ $value", false)]
    [InlineData("param([datetime]^ $value)", false)]
    [InlineData("$values[1]^", false)]
    [InlineData("Write-Output '[datetime]^'", false)]
    [InlineData("Write-Output \"$([datetime]^) \"", false)]
    [InlineData("# [datetime]^", false)]
    [InlineData("using <# guard #> module './not-loaded.psm1'\n[datetime]^", false)]
    [InlineData("[System.Int32, PsaAbsentAssembly]\n[datetime]^", false)]
    [InlineData("#requires -Modules PsaAbsentModule\n[datetime]^", false)]
    public void ClosingBracketTriggersOnlyForAnUnoccupiedTypeExpression(string marked, bool expected)
    {
        var caret = marked.IndexOf('^');
        Assert.True(EditorCompletionTrigger.IsCandidate(']'));
        Assert.Equal(expected, EditorCompletionTrigger.IsEligible(marked.Remove(caret, 1), caret));
    }
}
