using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class IndexKeyCompletionTests
{
    [Theory]
    [InlineData("${stationMap}?[~", "${stationMap}[~")]
    [InlineData("${local:stationMap}?[~] | Out-Null # keep", "${local:stationMap}[~] | Out-Null # keep")]
    [InlineData("Write-Output (${stationMap}?[~])", "Write-Output (${stationMap}[~])")]
    [InlineData("$a = '?['; ${stationMap}?[~] # ?[", "$a = '?['; ${stationMap}[~] # ?[")]
    public void OnlyExactKeyRowsAreTransferredBackToTheOriginalCaret(string marked, string expectedProbe)
    {
        var caret = marked.IndexOf('~');
        var probeCaret = expectedProbe.IndexOf('~');
        var token = TestContext.Current.CancellationToken;
        CompletionItem first = new("'O'Brien'", "O'Brien", "dock", probeCaret, 0, CompletionKind.Property);
        CompletionItem second = new("'North relay'", "North relay", "station", probeCaret, 0, CompletionKind.Property);
        var source = marked.Remove(caret, 1);
        Assert.True(IndexKeyCompletion.OpensDirectSlot(source, caret));

        var items = IndexKeyCompletion.CompleteEmptyConditionalSlot(source, caret, (probe, position) =>
        {
            Assert.Equal(expectedProbe.Remove(probeCaret, 1), probe);
            Assert.Equal(probeCaret, position);
            return [first, second with { ReplacementIndex = position - 1 }, second with { ReplacementLength = 1 },
                second with { Kind = CompletionKind.ProviderItem }, second with { CompletionText = "Not a quoted key" }, second];
        }, token);

        Assert.Equal(new[] { first with { ReplacementIndex = caret, CompletionText = "'O''Brien'" },
            second with { ReplacementIndex = caret } }, items);
    }

    [Theory]
    [InlineData("${stationMap}?[~'North']", false)]
    [InlineData("${stationMap}?[~  'North']", false)]
    [InlineData("$stationMap?[~]", true)]
    [InlineData("$root.Map?[~]", false)]
    [InlineData("${env:HOME}?[~]", false)]
    [InlineData("'${stationMap}?[~]'", false)]
    [InlineData("# ${stationMap}?[~]", false)]
    [InlineData("Write-Output ${stationMap}?[~]", false)]
    [InlineData("using module MissingGuardWitness\n${stationMap}?[~]", false)]
    [InlineData("#requires -Modules MissingGuardWitness\n${stationMap}?[~]", false)]
    public void ConditionalProbeNeverAcceptsLookalikesOrDiscoverySources(string marked, bool ordinaryDirectSlot)
    {
        var caret = marked.IndexOf('~');
        var source = marked.Remove(caret, 1);
        Assert.Equal(ordinaryDirectSlot, IndexKeyCompletion.OpensDirectSlot(source, caret));
        Assert.Null(IndexKeyCompletion.CompleteEmptyConditionalSlot(source, caret,
            (_, _) => throw new InvalidOperationException("Unexpected normalized SDK query."), TestContext.Current.CancellationToken));
    }
}
