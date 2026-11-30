using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Tests;

public sealed class SnippetFieldLayoutTests
{
    [Fact]
    public void FindsExactRepeatsInSourceOrderWithoutChangingPowerShellText()
    {
        const string text = "$Station = 'North Ridge'\n$Station";
        var snippet = new SnippetDefinition("Reading", "", text, ["North Ridge", "Station"]);

        Assert.Equal(new[] { new SnippetFieldOccurrence("Station", 1), new("North Ridge", 12), new("Station", 26) },
            SnippetFieldLayout.Resolve(snippet));
        Assert.Equal(text, snippet.ScriptText);
    }

    [Theory]
    [InlineData("Station", "North\nRidge")]
    [InlineData("Station", "not present")]
    [InlineData("Station", "ation")]
    [InlineData("Station", "Station")]
    [InlineData("Station", "Name")]
    [InlineData("Station", "")]
    public void InvalidOrAmbiguousFieldsKeepTheSnippetPlain(string first, string second) =>
        Assert.Empty(SnippetFieldLayout.Resolve(new("Bad", "", "$StationName", [first, second])));

    [Fact]
    public void DoesNotCreateAnUnboundedNumberOfLinkedSegments()
    {
        var source = string.Join("; ", Enumerable.Repeat("$field", 65));

        Assert.Empty(SnippetFieldLayout.Resolve(new("Large", "", source, ["field"])));
    }
}
