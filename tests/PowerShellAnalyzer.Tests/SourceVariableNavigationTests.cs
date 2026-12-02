using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class SourceVariableNavigationTests
{
    [Fact]
    public async Task IdentifiesRepresentationsAndSelectsTheClosestDirectAssignment()
    {
        const string source = """
            $options = @{ InputObject = 'first' }
            $options = @{ InputObject = 'next' }
            # $options must not match
            '$options must not match either'
            "Show ${options}"
            Write-Output @OPTIONS
            $options += @{}
            """;
        var result = await FindAsync(source, "@OPTIONS", 8);
        Assert.True(result.IsVariable);
        var references = Assert.IsType<WorkspaceReferences>(result.References);
        Assert.True(references.IsSourceVariable);
        Assert.Equal(2, result.Definition!.Line);
        Assert.Equal(["Assignment", "Assignment", "Read", "Splat", "Read/write"], references.Entries.Select(site => site.Kind));
        Assert.Equal(["$options", "$options", "${options}", "@OPTIONS", "$options"],
            references.Entries.Select(site => source.Substring(site.Offset, site.Length)));
    }

    [Fact]
    public async Task DoesNotMergeParameterReadsWithTheCallerOrNestedScriptBlock()
    {
        const string source = """
            $Zone = 'caller'
            function Show-Route($Zone = 'Local') {
                "Zone: $local:zone"
                1 | ForEach-Object { $Zone }
                function Test-Child { $Zone }
                $Zone = 'next'
                [void] $Zone
            }
            """;
        var result = await FindAsync(source, "$local:zone");
        var references = Assert.IsType<WorkspaceReferences>(result.References);
        Assert.Equal(2, result.Definition!.Line);
        Assert.Equal(["Parameter", "Read", "Assignment", "Read"], references.Entries.Select(site => site.Kind));
        Assert.Equal([2, 3, 6, 7], references.Entries.Select(site => site.Line));
        Assert.True(references.OmittedVariableSites > 0);
        var callerRead = await FindAsync(source, "$Zone }");
        Assert.True(callerRead.IsVariable);
        Assert.Null(callerRead.Definition);
    }

    [Fact]
    public async Task ReadsInNamedBlocksUseTheBeginInitializerInsteadOfAParentOrProcessWrite()
    {
        const string source = """
            function Show-Route {
                begin { [int]$routeCount = 0 }
                process { $routeCount++; $routeCount }
                end { "Total: $routeCount" }
            }
            """;
        var result = await FindAsync(source, "$routeCount++");
        Assert.Equal(2, result.Definition!.Line);
        Assert.Equal(["Assignment", "Read/write", "Read", "Read"], result.References!.Entries.Select(site => site.Kind));
    }

    [Theory]
    [InlineData("$value\n$value = 4", "$value")]
    [InlineData("if ($true) { $value = 3 }; $value", "; $value", 3)]
    [InlineData("$value = $value + 2", " = $value", 4)]
    [InlineData("$value = 4; $env:value", "$env:value")]
    [InlineData("$value = 4; $global:value", "$global:value")]
    [InlineData("$value = 4; { $using:value }", "$using:value")]
    public async Task DeclinesBindingsThatWouldRequireRuntimeInference(string source, string marker, int offset = 1)
    {
        var result = await FindAsync(source, marker, offset);
        Assert.True(result.IsVariable);
        Assert.Null(result.Definition);
    }

    [Fact]
    public async Task ForeachVariableIsKnownInItsBodyButNotAfterAnEmptyLoop()
    {
        const string source = """
            foreach ($item in $items) {
                "Item: $item"
            }
            $item
            """;
        var result = await FindAsync(source, "Item: $item", 8);
        Assert.Equal(1, result.Definition!.Line);
        Assert.Equal(["Loop variable", "Read"], result.References!.Entries.Select(site => site.Kind));
        Assert.Null((await FindAsync(source, "\n$item", 2)).Definition);
    }

    [Fact]
    public async Task CommandOnVariableContainingLineStillUsesItsOwnNavigation()
    {
        var source = "$value = Get-Date";
        var result = await FindAsync(source, "Get-Date");
        Assert.False(result.IsVariable);
    }

    private static Task<SourceVariableNavigation> FindAsync(string source, string marker, int delta = 1)
    {
        var offset = source.IndexOf(marker, StringComparison.Ordinal);
        Assert.True(offset >= 0);
        return PowerShellScriptParseService.GetSourceVariableNavigationAsync(new(null, "Draft.ps1", source, null),
            offset + delta, TestContext.Current.CancellationToken);
    }
}
