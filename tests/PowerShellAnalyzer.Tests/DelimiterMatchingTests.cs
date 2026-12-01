using PowerShellAnalyzer.PowerShell;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Tests;

public sealed class DelimiterMatchingTests
{
    [Theory]
    [InlineData("if ($ok) { '}' } # }", "{", "}", 0)]
    [InlineData("$settings = @{ Name = '}' }", "@{", "}", 1)]
    [InlineData("$items = @(1, (2 + 3))", "@(", ")", 0)]
    [InlineData("$items = $(Get-Item)", "$(", ")", 1)]
    [InlineData("[System.Collections.Generic.List[string]]::new()", "[System", "]]", 0)]
    [InlineData("${map}?['key']", "?[", "]", 1)]
    [InlineData("\"literal ( $(1 + (2 * 3)) ) tail\"", "$(", "))", 0)]
    [InlineData("@\"\n[ ] $(Get-Item)\n\"@", "$(", ")", 0)]
    public async Task UsesNativeDelimitersWithoutPairingLiteralPunctuation(string source, string open, string close, int openerCaret)
    {
        var start = source.IndexOf(open, StringComparison.Ordinal);
        var end = open == "{" ? source.IndexOf("} #", StringComparison.Ordinal) :
            source.LastIndexOf(close, StringComparison.Ordinal) + close.Length - 1;
        var outgoing = await FindAsync(source, start + openerCaret);
        Assert.NotNull(outgoing);
        Assert.Equal(start, outgoing.OpenOffset);
        Assert.Equal(end, outgoing.DestinationOffset);
        Assert.Equal(end + 1, outgoing.EndOffset);
        Assert.True(outgoing.FromOpening);
        var returning = await FindAsync(source, end);
        Assert.NotNull(returning);
        Assert.Equal(start, returning.DestinationOffset);
        Assert.False(returning.FromOpening);
    }

    [Fact]
    public async Task AdjacentDelimitersPreferTheOneUnderTheCaretAndEndOfFileUsesThePreviousOne()
    {
        const string source = "@{ Values = @((1))}";
        var innerClose = source.IndexOf("))", StringComparison.Ordinal);
        Assert.Equal(source.IndexOf("(1", StringComparison.Ordinal),
            (await FindAsync(source, innerClose))?.DestinationOffset);
        Assert.Equal(source.IndexOf("@(", StringComparison.Ordinal),
            (await FindAsync(source, innerClose + 1))?.DestinationOffset);
        Assert.Equal(0, (await FindAsync(source, source.Length - 1))?.DestinationOffset);
        Assert.Equal(0, (await FindAsync(source, source.Length))?.DestinationOffset);
        Assert.Null(await FindAsync("(1))", 3)); // An unmatched delimiter under the caret still takes precedence.
    }

    [Theory]
    [InlineData("'text { }'", "{")]
    [InlineData("# this is not an opener (", "(")]
    [InlineData("\"literal [ literal $([int]2)\"", "[")]
    [InlineData("Get-Item --% (--literal)", "(")]
    [InlineData("@{ item = (1 + 2 }", "@{")]
    [InlineData("{ Write-Output x", "{")]
    [InlineData("#requires -Modules DoesNotNeedToExist\n{ 1 }", "{")]
    public async Task DeclinesPunctuationWithoutAVerifiablePair(string source, string at)
    {
        Assert.Null(await FindAsync(source, source.IndexOf(at, StringComparison.Ordinal)));
    }

    private static Task<ScriptDelimiterMatch?> FindAsync(string source, int caretOffset) =>
        new PowerShellScriptParseService().FindDelimiterMatchAsync(source, caretOffset, TestContext.Current.CancellationToken);
}
