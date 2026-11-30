using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class FunctionHelpScaffoldSdkTests
{
    private readonly PowerShellFunctionHelpScaffoldService _service = new();
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("function Get-PsaScaffold|([string]$Widget, [switch]$Force) { throw 'Do not invoke this function' }")]
    [InlineData("function Get-PsaScaffold {\r\n\t[CmdletBinding()]\r\n\tparam([Alias('w')][string]$Widget, [switch]$Force)\r\n\tthrow| 'Do not invoke this function'\r\n}\r\n")]
    public async Task GeneratedHelpIsConsumedByGetHelpWithoutRunningTheFunction(string draft)
    {
        var caret = draft.IndexOf('|');
        var source = draft.Remove(caret, 1);
        var edit = Assert.IsType<FunctionHelpScaffold>(await _service.CreateAsync(source, caret, Cancellation));
        Assert.Equal(source.IndexOf('{') + 1, edit.Offset);
        Assert.Equal("Describe what this function does.", edit.Text.Substring(edit.SynopsisOffset, edit.SynopsisLength));
        Assert.True(edit.Text.IndexOf(".PARAMETER Widget", StringComparison.Ordinal) <
            edit.Text.IndexOf(".PARAMETER Force", StringComparison.Ordinal));
        Assert.DoesNotContain(".PARAMETER Verbose", edit.Text);
        Assert.DoesNotContain(".PARAMETER w\r\n", edit.Text, StringComparison.OrdinalIgnoreCase);
        if (source.Contains("\r\n", StringComparison.Ordinal))
        {
            Assert.StartsWith("\r\n\t<#", edit.Text);
            Assert.DoesNotContain('\n', edit.Text.Replace("\r\n", "", StringComparison.Ordinal));
        }

        var withHelp = source.Insert(edit.Offset, edit.Text);
        Assert.Equal(source, withHelp.Remove(edit.Offset, edit.Text.Length));
        Assert.Null(await _service.CreateAsync(withHelp, caret < edit.Offset ? caret : caret + edit.Text.Length, Cancellation));

        await using var session = new PowerShellSession("function-help-scaffold");
        var result = await RunAsync(session, withHelp + "\nGet-Help Get-PsaScaffold -Full | Out-String");
        Assert.Contains("Describe what this function does.", result);
        Assert.Contains("Describe the behavior in more detail.", result);
        Assert.Contains("Describe Widget.", result);
        Assert.Contains("Describe Force.", result);
    }

    [Fact]
    public async Task ScaffoldForOuterFunctionDoesNotBecomeTheFirstNestedFunctionsHelp()
    {
        const string source = """
            function Invoke-PsaOuter {
                function Get-PsaInner { param($Inner) }
                Get-Help Get-PsaInner -Full | Out-String
            }
            """;
        var outer = Assert.IsType<FunctionHelpScaffold>(await _service.CreateAsync(source, 0, Cancellation));
        Assert.DoesNotContain(".PARAMETER", outer.Text);
        var nestedCaret = source.IndexOf("Get-PsaInner", StringComparison.Ordinal);
        var inner = Assert.IsType<FunctionHelpScaffold>(await _service.CreateAsync(source, nestedCaret, Cancellation));
        Assert.True(inner.Offset > outer.Offset);
        Assert.Contains(".PARAMETER Inner", inner.Text);

        await using var session = new PowerShellSession("nested-function-help-scaffold");
        var help = await RunAsync(session, source.Insert(outer.Offset, outer.Text) + "\nInvoke-PsaOuter");
        Assert.DoesNotContain("Describe what this function does.", help);
    }

    [Theory]
    [InlineData("function Get-Test { # .SYNOPSIS|\n Write-Output 1\n}")]
    [InlineData("function Get-Test { <# ordinary |comment #> Write-Output 1 }")]
    [InlineData("function Get-Test { ###|\n Write-Output 1\n}")]
    [InlineData("function Get-Test { '### |<summary>' }")]
    [InlineData("function Get-Test { Write-Output prefix\"quoted |argument\" }")]
    [InlineData("function Get-Test { Write-Output prefix\u2018quoted |argument\u2019 }")]
    [InlineData("function Get-Test { @'\n### |<summary>\n'@\n}")]
    [InlineData("function Get-Test { \"$(\nfunction Get-Fake| {}\n)\" }")]
    [InlineData("function Get-Test {}|\n")]
    [InlineData("|Get-Test\nfunction Get-Test {}")]
    [InlineData("class Example { [void] Method|() {} }")]
    [InlineData("filter Get-Test| { $_ }")]
    [InlineData("function Get-Test| { param($Name)")]
    [InlineData("function Get-Test| {}\nWrite-Output (")]
    [InlineData("function Get-Test| { param(${Bad#>Name}) }")]
    [InlineData("function Get-Test| { param(\n# Custom parameter help\n$Name) }")]
    [InlineData("function Get-Test| { # Inline comment\n Write-Output 1\n}")]
    [InlineData("# .SYNOPSIS\n# Existing help\nfunction Get-Test| {}")]
    [InlineData("function Get-Test| {\n Write-Output 1\n<#\n.SYNOPSIS\nExisting help\n#>\n}")]
    [InlineData("function Get-Test| {\n<#\n.EXTERNALHELP missing-help.xml\n#>\n}")]
    [InlineData("using assembly ./missing.dll\nfunction Get-Test| {}")]
    [InlineData("function Get-Test| { param([Example, SomeAssembly]$Value) }")]
    [InlineData("configuration Example {}\nfunction Get-Test| {}")]
    public async Task RejectsUnsupportedCaretPositionsAndUnsafeOrAlreadyDocumentedDrafts(string draft)
    {
        var caret = draft.IndexOf('|');
        Assert.Null(await _service.CreateAsync(draft.Remove(caret, 1), caret, Cancellation));
    }

    [Fact]
    public async Task LegacyXmlIsRegularCommentAndIsPreservedWhenInsertingHelp()
    {
        const string source = "### <summary>Legacy doc text</summary>\nfunction Get-PsaLegacy { throw 'Not invoked' }";
        await using var session = new PowerShellSession("legacy-function-help");
        var before = await RunAsync(session, source + "\nGet-Help Get-PsaLegacy -Full | Out-String");
        Assert.DoesNotContain("Legacy doc text", before);

        var edit = Assert.IsType<FunctionHelpScaffold>(await _service.CreateAsync(source, source.IndexOf("function", StringComparison.Ordinal), Cancellation));
        var edited = source.Insert(edit.Offset, edit.Text);
        Assert.StartsWith("### <summary>Legacy doc text</summary>\n", edited);
        var after = await RunAsync(session, edited + "\nGet-Help Get-PsaLegacy -Full | Out-String");
        Assert.Contains("Describe what this function does.", after);
        Assert.DoesNotContain("Legacy doc text", after);
    }

    [Fact]
    public async Task StaticParametersDoNotEvaluateDefaultsOrDynamicparamAndUsingModuleIsDeclined()
    {
        const string source = """
            throw 'The draft was executed'
            function Get-PsaStatic {
                param($Widget = $(throw 'The default was executed'))
                dynamicparam { throw 'Dynamic parameters ran' }
                end { throw 'The function was executed' }
            }
            """;
        var edit = Assert.IsType<FunctionHelpScaffold>(await _service.CreateAsync(source, source.IndexOf("function", StringComparison.Ordinal), Cancellation));
        Assert.Contains(".PARAMETER Widget", edit.Text);

        var directory = Directory.CreateDirectory(Path.Combine(TestPaths.FindRepoRoot(), "Agentworking", $"help-module-{Guid.NewGuid():N}"));
        try
        {
            var marker = Path.Combine(directory.FullName, "loaded");
            var module = Path.Combine(directory.FullName, "PsaScaffoldFixture.psm1");
            await File.WriteAllTextAsync(module, "Set-Content (Join-Path $PSScriptRoot loaded) 'loaded'", Cancellation);
            foreach (var separator in new[] { " ", " <# separator #> `\n " })
            {
                var withModule = $"using{separator}module '{module}'\n" + source;
                Assert.Null(await _service.CreateAsync(withModule, withModule.IndexOf("function", StringComparison.Ordinal), Cancellation));
            }
            Assert.False(File.Exists(marker));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static async Task<string> RunAsync(PowerShellSession session, string script)
    {
        var events = await session.ExecuteAsync(new ExecutionRequest(script), Cancellation);
        var finished = new List<ExecutionSummary>();
        await foreach (var item in events.ReadAllAsync(Cancellation))
        {
            if (item is ExecutionCompletedEvent completed)
            {
                finished.Add(completed.Summary);
            }
        }

        var result = Assert.Single(finished);
        Assert.Empty(result.Errors);
        return Assert.IsType<string>(Assert.Single(result.OutputObjects));
    }
}
