using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class ScriptParseServiceIntegrationTests
{
    [Theory]
    [InlineData("using module './Do Not Load.psm1'")]
    [InlineData("using module @{ ModuleName = 'Pkg'; RequiredVersion = '2.0' }")]
    [InlineData("using assembly './DisposableProbe.dll'")]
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
    [InlineData("using `\nmodule CustomModel\nWrite-Output @")]
    [InlineData("using module $Env:MODULE\nWrite-Output @")]
    [InlineData("using module CustomModel; Write-Output @")]
    [InlineData("Write-Output @\nusing module CustomModel")]
    [InlineData("using module CustomModel\n[Type, AssemblyProbe]::Static()")]
    [InlineData("using assembly 'Probe.dll'\nconfiguration ShouldNotRun {}")]
    [InlineData("#requires -Modules @{ ModuleName = (Get-Date); ModuleVersion = '1.0' }\nWrite-Output @")]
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
