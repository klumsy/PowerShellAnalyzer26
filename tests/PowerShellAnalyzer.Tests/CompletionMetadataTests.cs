using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.Application.Models;
using SdkCompletionKind = System.Management.Automation.CompletionResultType;

namespace PowerShellAnalyzer.Tests;

public sealed class CompletionMetadataTests
{
    [Fact]
    public void ApplicationKindsMirrorSdkNamesAndValues()
    {
        Assert.Equal(Enum.GetNames<SdkCompletionKind>(), Enum.GetNames<CompletionKind>());
        Assert.Equal(Enum.GetValues<SdkCompletionKind>().Select(kind => (int)kind),
            Enum.GetValues<CompletionKind>().Select(kind => (int)kind));
    }

    [Fact]
    public void ProjectionUsesDistinctKindIconsAndReadableLabels()
    {
        var candidates = Enum.GetValues<CompletionKind>()
            .Select(kind => new CompletionSuggestionViewModel(new CompletionItem("candidate", "", "", Kind: kind)))
            .ToArray();

        Assert.Equal(
            ["Text", "History", "Command", "Provider item", "Provider container", "Property", "Method",
                "Parameter name", "Parameter value", "Variable", "Namespace", "Type", "Keyword", "Dynamic keyword"],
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
}
