using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class PowerShellWorkspaceRuleAnalyzerTests
{
    [Fact]
    public async Task OfficialRulesReportExactSpansWithoutLoadingModulePreamblesOrRunningTheScript()
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("PSA_TEST_SCRIPTANALYZER") == "1",
            "Set PSA_TEST_SCRIPTANALYZER=1 with PSScriptAnalyzer installed in the test pwsh.");
        var token = TestContext.Current.CancellationToken;
        var folder = Directory.CreateTempSubdirectory("psa-rule-analysis-");
        try
        {
            var marker = Path.Combine(folder.FullName, "executed.txt");
            var code = $"[IO.File]::WriteAllText('{marker.Replace("'", "''", StringComparison.Ordinal)}', 'unexpected')";
            var module = Path.Combine(folder.FullName, "NoImport.psm1");
            await File.WriteAllTextAsync(module, code, token);
            var text = $"using module '{module.Replace("'", "''", StringComparison.Ordinal)}'\r\n" +
                $"#requires -Version 7.0\r\n# \u00E9\r\n{code}\r\ngci";
            var source = new WorkspaceSource(null, "Memory.ps1", text, null);
            var request = new WorkspaceSources([source], 0, false);
            var result = await new PowerShellWorkspaceRuleAnalyzer().AnalyzeAsync(request, token);
            Assert.Null(result.AnalyzerStatus);
            Assert.Equal(1, result.ParsedSources);
            Assert.Equal(1, result.SyntaxOnlySources);
            var report = Assert.Single(result.Reports);
            Assert.Same(source, report.Source);
            var issue = Assert.Single(report.Parse.Issues, issue => issue.RuleId == "PSAvoidUsingCmdletAliases");
            Assert.Equal("Warning", issue.RuleSeverity);
            Assert.Equal(5, issue.Line);
            Assert.Equal(1, issue.Column);
            Assert.Equal("gci", text[issue.StartOffset..issue.EndOffset]);
            var correction = Assert.IsType<ScriptRuleCorrection>(issue.Correction);
            Assert.Equal(issue.StartOffset, correction.Offset);
            Assert.Equal("gci", correction.Before);
            Assert.Equal("Get-ChildItem", correction.After);
            Assert.False(File.Exists(marker));
        }
        finally { folder.Delete(recursive: true); }
    }

    [Fact]
    public async Task ComputedDependenciesAreSkippedWithoutRequestingAPowerShellProcess()
    {
        var text = "using module $env:SomeModule\ngci";
        var result = await new PowerShellWorkspaceRuleAnalyzer().AnalyzeAsync(
            new([new(null, "Unsafe.ps1", text, null)], 0, false), TestContext.Current.CancellationToken);
        Assert.Equal(1, result.SkippedByParser);
        Assert.Empty(result.Reports);
        Assert.Equal("No eligible PowerShell sources to analyze.", result.AnalyzerStatus);
    }

    [Fact]
    public async Task MissingOptionalModuleReportsAnInstallationHintAndSyntaxParsingStillWorks()
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("PSA_TEST_SCRIPTANALYZER_MISSING") == "1",
            "Set PSA_TEST_SCRIPTANALYZER_MISSING=1 with pwsh installed but no PSScriptAnalyzer module visible.");
        var token = TestContext.Current.CancellationToken;
        var result = await new PowerShellWorkspaceRuleAnalyzer().AnalyzeAsync(
            new([new(null, "Test.ps1", "gci", null)], 0, false), token);
        Assert.Equal("Install PSScriptAnalyzer in the PowerShell used by this app, then try again.", result.AnalyzerStatus);
        Assert.Empty(result.Reports);
        var parse = await new PowerShellScriptParseService().ParseEditorSourceAsync("Write-Output @", token);
        Assert.NotNull(parse);
        Assert.Single(parse.Issues);
    }
}
