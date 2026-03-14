using PowerShellAnalyzer.Infrastructure;

namespace PowerShellAnalyzer.Tests;

public sealed class FileSnippetCatalogTests
{
    [Fact]
    public async Task LoadsRepoSnippetFiles()
    {
        var repoRoot = TestPaths.FindRepoRoot();
        var catalog = new FileSnippetCatalog(Path.Combine(repoRoot, "Agentworking", "Snippets"));

        var snippets = await catalog.GetSnippetsAsync();

        Assert.NotEmpty(snippets);
        Assert.Contains(snippets, snippet => snippet.Name == "GetProcessGrid");
        Assert.Contains(snippets, snippet => snippet.Name == "XmlSample");
        Assert.All(snippets, snippet => Assert.False(string.IsNullOrWhiteSpace(snippet.ScriptText)));
    }
}
