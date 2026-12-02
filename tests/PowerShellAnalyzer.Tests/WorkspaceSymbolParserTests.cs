using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class WorkspaceSymbolParserTests
{
    [Fact]
    public void ProjectsKindsAndExactOffsetsWithoutMisreadingCommentsOrStrings()
    {
        const string source = """
            #region @1 Route checks
            # function CommentOnly {}
            $text = 'class TextOnly {}'
            Write-Output ok #region Not a region directive
            #regioning Not a region directive
            function Get-Routé { 42 }
            filter Select-Relay { $_ }
            enum State { Ready; Offline }
            class Relay {
                [string] Describe() { return 'North' }
                [string] Describe([int] $count) { return 'North' }
            }
            #endregion
            Write-Output @
            """;
        var symbols = new WorkspaceSymbolParser().Parse(source, TestContext.Current.CancellationToken);
        Assert.NotNull(symbols);
        Assert.Equal(7, symbols.Count);
        Assert.Contains(symbols, item => item is { Name: "@1 Route checks", Kind: SourceSymbolKind.Region, Line: 1, Column: 1 });
        Assert.Contains(symbols, item => item is { Name: "Get-Routé", Kind: SourceSymbolKind.Function, Line: 6, Column: 10 });
        Assert.Contains(symbols, item => item is { Name: "Select-Relay", Kind: SourceSymbolKind.Filter });
        Assert.Contains(symbols, item => item is { Name: "State", Kind: SourceSymbolKind.Enum });
        Assert.Contains(symbols, item => item is { Name: "Relay", Kind: SourceSymbolKind.Class });
        var methods = symbols.Where(item => item is { Name: "Describe", Container: "Relay", Kind: SourceSymbolKind.Method }).ToArray();
        Assert.Equal(2, methods.Length);
        Assert.NotEqual(methods[0].Offset, methods[1].Offset);
        Assert.All(symbols.Where(item => item.Kind != SourceSymbolKind.Region),
            item => Assert.Equal(item.Name, source.Substring(item.Offset, item.Name.Length)));
    }

    [Fact]
    public void AssociatesNestedRegionAndDeclarationRangesWithExactSource()
    {
        const string source = "#region Outer\r\n#region Inner\r\nfunction Get-Leaf {\r\n  'one'\r\n}\r\n" +
            "#endregion\r\n#endregion\r\n#region Unfinished\r\nfunction Get-Outside {}";
        var symbols = new WorkspaceSymbolParser().Parse(source, TestContext.Current.CancellationToken)!;
        var outer = Assert.Single(symbols, symbol => symbol.Name == "Outer");
        var inner = Assert.Single(symbols, symbol => symbol.Name == "Inner");
        var leaf = Assert.Single(symbols, symbol => symbol.Name == "Get-Leaf");
        var unfinished = Assert.Single(symbols, symbol => symbol.Name == "Unfinished");
        var outside = Assert.Single(symbols, symbol => symbol.Name == "Get-Outside");
        Assert.Equal("function Get-Leaf {\r\n  'one'\r\n}", source[leaf.ScopeStart..leaf.ScopeEnd]);
        Assert.True(outer.ScopeStart < inner.ScopeStart && inner.ScopeStart < leaf.ScopeStart);
        Assert.True(leaf.ScopeEnd < inner.ScopeEnd && inner.ScopeEnd < outer.ScopeEnd);
        Assert.Equal("#region Unfinished", source[unfinished.ScopeStart..unfinished.ScopeEnd]);
        Assert.True(unfinished.ScopeEnd < outside.ScopeStart);
    }

    [Fact]
    public async Task ReadsDeclarationsAfterSimplePreambleWithoutImportingOrExecutingIt()
    {
        var token = TestContext.Current.CancellationToken;
        var root = Directory.CreateTempSubdirectory("psa-symbol-no-import-");
        try
        {
            var module = Path.Combine(root.FullName, "Probe.psm1").Replace('\\', '/');
            var marker = Path.Combine(root.FullName, "imported.txt");
            await File.WriteAllTextAsync(module, "$env:PSA_TEST_SYMBOL_IMPORT = 'yes'\n" +
                $"[IO.File]::WriteAllText('{marker.Replace("'", "''")}', 'executed')\nclass ProbeType {{ }}", token);
            var source = $"#requires -Version 7.4\r\nusing module '{module}'\r\nusing assembly Missing.dll\r\n" +
                "function Get-RoutePath {}\r\n. ./SomeScript.ps1";
            var symbol = Assert.Single(new WorkspaceSymbolParser().Parse(source, token)!);
            Assert.Equal(4, symbol.Line);
            Assert.Equal(source.IndexOf("Get-RoutePath", StringComparison.Ordinal), symbol.Offset);
            Assert.False(File.Exists(marker));
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData("using <# comment #> module './a.psm1'\nfunction Get-Example {}")]
    [InlineData("using module @{ ModuleName = 'a'; ModuleVersion = '2.0' }\nfunction Get-Example {}")]
    [InlineData("configuration Sample { }")]
    [InlineData("function Get-Example { [System.String, UnknownAssembly] }")]
    [InlineData("function Get-Example {}\n#requires -Modules @{ ModuleName = 'a' }")]
    public void RejectsUnprovenDiscoveryForms(string source) =>
        Assert.Null(new WorkspaceSymbolParser().Parse(source, TestContext.Current.CancellationToken));
}
