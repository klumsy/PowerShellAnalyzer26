using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class ScriptParseServiceIntegrationTests
{
    [Theory]
    [InlineData("using module './Do Not Load.psm1'")]
    [InlineData("using module @{ ModuleName = 'Pkg'; RequiredVersion = '2.0' }")]
    [InlineData("using assembly './DisposableProbe.dll'")]
    [InlineData("using module CustomModel; using assembly './DisposableProbe.dll'")]
    [InlineData("#requires -Modules 'First', @{ ModuleName = 'Second'; ModuleVersion = '1.0' }")]
    [InlineData("#requires -Version 7.5 -PSEdition Core -RunAsAdministrator")]
    public async Task DependencyPreambleChecksBodyAndKeepsOriginalCoordinates(string directive)
    {
        var header = "<# Copyright \U0001F41A\r\n#>\r\nusing namespace System.Text\r\n" + directive + "\r\n";
        var body = "#region @1 body\r\nfunction Invoke-Local {\r\n    Write-Output @\r\n}\r\n#endregion";
        var script = header + body;
        var parser = new PowerShellScriptParseService();
        var result = Assert.IsType<ScriptParseResult>(await parser.ParseWorkspaceSourceAsync(script, TestContext.Current.CancellationToken));
        Assert.True(result.IsSyntaxOnly);
        Assert.Null(result.ParagraphLayout);
        var issue = Assert.Single(result.Issues);
        Assert.Equal((7, 18, script.IndexOf("@\r\n", StringComparison.Ordinal), "@"),
            (issue.Line, issue.Column, issue.StartOffset, issue.ExtentText));
        var region = Assert.Single(result.Folds, fold => fold.Kind == ScriptFoldKind.Region);
        Assert.Equal(header.Length, region.StartOffset);
        Assert.Equal(script.Length, region.EndOffset);
        Assert.Collection(result.DocumentSymbols,
            symbol => Assert.Equal((SourceSymbolKind.Region, header.Length, script.Length),
                (symbol.Kind, symbol.ScopeStart, symbol.ScopeEnd)),
            symbol => Assert.Equal((SourceSymbolKind.Function, script.IndexOf("Invoke-Local", StringComparison.Ordinal)),
                (symbol.Kind, symbol.Offset)));
    }

    [Fact]
    public async Task SyntaxOnlyCheckDoesNotTreatAnImportedBaseTypeAsAnError()
    {
        const string source = "using module CustomModel\nclass Local : CustomBase { }";
        var result = Assert.IsType<ScriptParseResult>(await new PowerShellScriptParseService().ParseEditorSourceAsync(
            source, TestContext.Current.CancellationToken));
        Assert.True(result.IsSyntaxOnly);
        Assert.Empty(result.Issues);
    }

    [Theory]
    [InlineData("using `\r\nmodule CustomModel\r\n", "")]
    [InlineData("using module @{\r\n ModuleName = 'CustomModel'\r\n RequiredVersion = '2.0'\r\n}\r\n", "")]
    [InlineData("using module CustomModel; ", "")]
    [InlineData("$x = 1 #requires -Version:7.0\r\n", "\r\n#requires -Modules 'Telemetry'")]
    [InlineData("function Get-Markers {\r\n    #requires -Modules 'Telemetry'\r\n    'ready'\r\n}\r\n", "")]
    [InlineData("$literal = @'\r\n#requires -Modules $(Get-Date)\r\n'@\r\n", "\r\n#requires -Modules 'Telemetry'")]
    public async Task ContinuedUsingAndScriptWideRequirementsKeepTheBodyOffsets(string before, string after)
    {
        const string erroneousBody = "Write-Output @";
        var source = before + erroneousBody + after;
        var result = Assert.IsType<ScriptParseResult>(await new PowerShellScriptParseService().ParseWorkspaceSourceAsync(
            source, TestContext.Current.CancellationToken));
        Assert.True(result.IsSyntaxOnly);
        Assert.Null(result.ParagraphLayout);
        var issue = Assert.Single(result.Issues);
        Assert.Equal((before.Length + erroneousBody.Length - 1, before.Length + erroneousBody.Length, "@"),
            (issue.StartOffset, issue.EndOffset, issue.ExtentText));
    }

    [Fact]
    public void TheDirectiveSeparatorMustNotBeInsideCommentOrLiteralText()
    {
        const string source = "using module 'First;part.psm1' # ; just a note`\r\nusing module Real; 'body'";
        var scan = Assert.IsType<SyntaxOnlyDependencyPreamble.UsingScan>(SyntaxOnlyDependencyPreamble.ReadUsingPreamble(source));
        Assert.Equal(2, scan.Dependencies.Length);
        Assert.Equal(source.Length, scan.Text.Length);
        Assert.Contains("# ; just a note`\r\n", scan.Text);
        Assert.EndsWith("; 'body'", scan.Text);
    }

    [Fact]
    public async Task AutomaticParsingRetainsUnqualifiedGenericTypesAndOrdinaryParagraphLayout()
    {
        const string source = "[System.Collections.Generic.Dictionary[string, int]]::new()";
        var result = Assert.IsType<ScriptParseResult>(await new PowerShellScriptParseService().ParseEditorSourceAsync(
            source, TestContext.Current.CancellationToken));
        Assert.Empty(result.Issues);
        Assert.False(result.IsSyntaxOnly);
        Assert.NotNull(result.ParagraphLayout);
    }

    [Theory]
    [InlineData("using `\nmodule $Env:MODULE\nWrite-Output @")]
    [InlineData("using module $Env:MODULE\nWrite-Output @")]
    [InlineData("using module CustomModel; using module $Env:MODULE; Write-Output @")]
    [InlineData("Write-Output @\nusing module CustomModel")]
    [InlineData("using module CustomModel\n[Type, AssemblyProbe]::Static()")]
    [InlineData("using assembly 'Probe.dll'\nconfiguration ShouldNotRun {}")]
    [InlineData("#requires -Modules @{ ModuleName = (Get-Date); ModuleVersion = '1.0' }\nWrite-Output @")]
    [InlineData("function Convert-Report {\n    #requires -Modules $(Get-Date)\n    Write-Output @\n}")]
    [InlineData("#requires -Modules $(Get-Date)\nusing module CustomModel\nWrite-Output @")]
    [InlineData("using module @{\n#requires -Modules $(Get-Date)\nModuleName='Pkg'\nModuleVersion='1.0'\n}\nWrite-Output @")]
    [InlineData("Write-Output @ #requiresx -Version 7.0")]
    public async Task UnsupportedDependencyOrDiscoverySyntaxIsNotReportedAsChecked(string source)
    {
        var parser = new PowerShellScriptParseService();
        Assert.Null(await parser.ParseWorkspaceSourceAsync(source, TestContext.Current.CancellationToken));
        Assert.Null(await parser.ParseEditorSourceAsync(source, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ReportsDistinctPowerShellExtentsOnTheSameLineAfterCrLf()
    {
        var parser = new PowerShellScriptParseService();
        const string prefix = "# diagnostics\r\n";
        var result = await parser.ParseAsync(prefix + "Write-Output @; Write-Output @", TestContext.Current.CancellationToken);

        Assert.Collection(result.Issues.OrderBy(issue => issue.Column),
            issue =>
            {
                Assert.Equal((2, 14, prefix.Length + 13, prefix.Length + 14),
                    (issue.Line, issue.Column, issue.StartOffset, issue.EndOffset));
                Assert.Equal("@", issue.ExtentText);
            },
            issue =>
            {
                Assert.Equal((2, 30, prefix.Length + 29, prefix.Length + 30),
                    (issue.Line, issue.Column, issue.StartOffset, issue.EndOffset));
                Assert.Equal("@", issue.ExtentText);
            });
    }

    [Fact]
    public async Task ValidatesWithoutInvokingTheScriptAndHonorsCancellation()
    {
        var parser = new PowerShellScriptParseService();
        const string script = "throw 'This script must not be executed by the parser'";
        Assert.Empty((await parser.ParseAsync(script, TestContext.Current.CancellationToken)).Issues);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => parser.ParseAsync(script, new CancellationToken(canceled: true)));
    }

    [Fact]
    public async Task OutlinesRealNestedPowerShellDelimitersAndStandaloneRegionsAtExactOffsets()
    {
        var script = "# UTF-16: \U0001F41A\r\n" + """
            class Example {
                [void] Run() {
                    #ReGiOn @1 example
                    if ($true) {
                        $data = @{
                            Value = { # script block expression
                                42
                            } # script block end
                        } # hashtable end
                    } # if end
                    #EnDrEgIoN
                } # method end
            } # class end
            function OneLine { 1 }
            """.ReplaceLineEndings("\r\n");
        var result = await new PowerShellScriptParseService().ParseAsync(script, TestContext.Current.CancellationToken);

        Assert.Empty(result.Issues);
        Assert.False(result.HasIncompleteInput);
        Assert.Equal(new[]
        {
            Span("{\r\n    [void]", "} # class end", 1, ScriptFoldKind.Block, "{...}"),
            Span("{\r\n        #ReGiOn", "} # method end", 1, ScriptFoldKind.Block, "{...}"),
            Span("#ReGiOn", "#EnDrEgIoN", "#EnDrEgIoN".Length, ScriptFoldKind.Region, "#region @1 example"),
            Span("{\r\n            $data", "} # if end", 1, ScriptFoldKind.Block, "{...}"),
            Span("@{", "} # hashtable end", 1, ScriptFoldKind.Hashtable, "@{...}"),
            Span("{ # script block expression", "} # script block end", 1, ScriptFoldKind.Block, "{...}")
        }, result.Folds);

        ScriptFold Span(string start, string end, int endLength, ScriptFoldKind kind, string title) =>
            new(script.IndexOf(start, StringComparison.Ordinal), script.IndexOf(end, StringComparison.Ordinal) + endLength,
                kind, title);
    }

    [Fact]
    public async Task LiteralAndCommentDelimitersDoNotCreateOrCloseFolds()
    {
        const string script = """
            function Real { # } #region inline
                # {
                # }
                42 #region inline
                #endregion
                $single = '{
            }'
                $double = "$(ForEach-Object {
                    1
                })"
                $variable = ${braces-are-part-of-the-variable}
                $literalHere = @'
            #region @1 fake
            { } @{
            #endregion
            '@
                $expandableHere = @"
            #region @2 fake
            @{ } $(ForEach-Object {
                2
            })
            #endregion
            "@
                <#
            #region fake
            {
            }
            #endregion
            #>
                #regional is not a directive
                #endregion
            }
            """;
        var result = await new PowerShellScriptParseService().ParseAsync(script, TestContext.Current.CancellationToken);

        Assert.Empty(result.Issues);
        Assert.Equal(new ScriptFold(script.IndexOf('{'), script.Length, ScriptFoldKind.Block, "{...}"),
            Assert.Single(result.Folds));
    }

    [Fact]
    public async Task IncompleteInputKeepsClosedBlocksAndRegionsWithoutInventingClosers()
    {
        const string script = """
            }
            function Incomplete {
                #region keep
                if ($true) {
                    'closed'
                }
                #endregion
                $pending = @'
            #region @2 fake
            }
            #endregion
            """;
        var result = await new PowerShellScriptParseService().ParseAsync(script, TestContext.Current.CancellationToken);

        Assert.NotEmpty(result.Issues);
        Assert.True(result.HasIncompleteInput);
        Assert.Equal(new[] { ScriptFoldKind.Region, ScriptFoldKind.Block }, result.Folds.Select(fold => fold.Kind));
        Assert.All(result.Folds, fold => Assert.True(fold.EndOffset < script.IndexOf("$pending", StringComparison.Ordinal)));
        Assert.Equal(script.IndexOf("{\n        'closed'", StringComparison.Ordinal), result.Folds[1].StartOffset);
    }
}
