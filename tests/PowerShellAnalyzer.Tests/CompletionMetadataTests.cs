using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.Application.Models;
using SdkCompletionKind = System.Management.Automation.CompletionResultType;

namespace PowerShellAnalyzer.Tests;

public sealed class CompletionMetadataTests
{
    [Fact]
    public void NativeKindsMirrorSdkNamesAndValues()
    {
        var native = Enum.GetValues<CompletionKind>().Where(kind => kind != CompletionKind.Event).ToArray();
        Assert.Equal(Enum.GetNames<SdkCompletionKind>(), native.Select(kind => kind.ToString()));
        Assert.Equal(Enum.GetValues<SdkCompletionKind>().Select(kind => (int)kind),
            native.Select(kind => (int)kind));
        Assert.False(Enum.IsDefined((SdkCompletionKind)CompletionKind.Event));
    }

    [Fact]
    public void ProjectionUsesDistinctKindIconsAndReadableLabels()
    {
        var candidates = Enum.GetValues<CompletionKind>()
            .Select(kind => new CompletionSuggestionViewModel(new CompletionItem("candidate", "", "", Kind: kind)))
            .ToArray();

        Assert.Equal(
            ["Text", "History", "Command", "Provider item", "Provider container", "Property", "Method",
                "Parameter name", "Parameter value", "Variable", "Namespace", "Type", "Keyword", "Dynamic keyword", "Event"],
            candidates.Select(candidate => candidate.KindName));
        Assert.All(candidates, candidate => Assert.NotEmpty(candidate.KindIconPath));
        Assert.Equal(candidates.Length, candidates.Select(candidate => candidate.KindIconPath).Distinct().Count());
    }

    [Fact]
    public void ProjectionShowsUnknownKindsAndKeepsInsertionSeparateFromDetails()
    {
        var item = new CompletionItem("Exact(", "Exact", "\nOverload one\nOverload two\n", Kind: (CompletionKind)99);
        var candidate = new CompletionSuggestionViewModel(item);

        Assert.Same(item, candidate.Item);
        Assert.Equal("Completion", candidate.KindName);
        Assert.NotEmpty(candidate.KindIconPath);
        Assert.Equal("Exact", candidate.DisplayText);
        Assert.Equal("Exact(", candidate.CompletionText);
        Assert.Equal("Overload one\nOverload two", candidate.DetailsText);

        var noMetadata = new CompletionSuggestionViewModel(new CompletionItem("'two words'", "", " "));
        Assert.Equal("'two words'", noMetadata.DisplayText);
        Assert.Equal("'two words'", noMetadata.DetailsText);
    }

    [Fact]
    public void SplatRowsShowTheirExactSigilAndKeepTheNativeVariableMetadata()
    {
        var item = new CompletionItem("@stationArgs", "stationArgs", "[hashtable]$stationArgs", Kind: CompletionKind.Variable);
        var candidate = new CompletionSuggestionViewModel(item);
        Assert.Same(item, candidate.Item);
        Assert.Equal("@stationArgs", candidate.DisplayText);
        Assert.Equal("stationArgs", candidate.ListItemText);
        Assert.Equal("Splat", candidate.KindName);
        Assert.Equal("[hashtable]$stationArgs", candidate.DetailsText);
        var ordinary = new CompletionSuggestionViewModel(item with { CompletionText = "$stationArgs" });
        Assert.Equal("Variable", ordinary.KindName);
        Assert.NotEqual(ordinary.KindIconPath, candidate.KindIconPath);
    }

    [Theory]
    [InlineData(" prod", "\u2420prod")]
    [InlineData("prod\t", "prod\u2409")]
    [InlineData(" \t ", "\u2420\u2409\u2420")]
    public void ParameterValueLabelsExposeOnlyEdgeWhitespace(string raw, string visible)
    {
        var item = new CompletionItem(raw, raw, "Original explanation", Kind: CompletionKind.ParameterValue);
        var candidate = new CompletionSuggestionViewModel(item);
        Assert.Same(item, candidate.Item);
        Assert.Equal(raw, candidate.CompletionText);
        Assert.Equal(visible, candidate.DisplayText);
        Assert.Contains(visible, candidate.DetailsText);
        Assert.Contains("Original explanation", candidate.DetailsText);
        Assert.Equal("two  words", new CompletionSuggestionViewModel(item with { ListItemText = "two  words" }).DisplayText);
    }
}
