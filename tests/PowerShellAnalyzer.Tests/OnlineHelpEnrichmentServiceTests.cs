using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Application.Services;

namespace PowerShellAnalyzer.Tests;

public sealed class OnlineHelpEnrichmentServiceTests
{
    internal const string ConceptFixture = """
        <html><body><main>
        <div class="content"><h1>about_Profiles</h1></div>
        <div id="rating">Do not render this site control.</div>
        <div class="content">
        <h2 id="short-description">Short description</h2><p>Use profiles to customize your session.</p>
        <h2 id="long-description">Long description</h2><p>A profile is a script PowerShell can load at startup.</p>
        <h2 id="inspect-the-profile">Inspect the profile</h2><p>Read the current profile path:</p>
        <pre><code class="lang-powershell">$PROFILE
        Test-Path -LiteralPath $PROFILE</code></pre>
        <ul><li>Keep shared tools in a module.</li><li>Keep personal preferences in your profile.</li></ul>
        </div></main></body></html>
        """;

    [Fact]
    public async Task RendersTheConceptBodySeparatelyFromTheHeadingAndSiteChrome()
    {
        var uri = PowerShellConceptTopics.GetReferenceUri("about_Profiles")!;
        var local = PowerShellConceptTopics.MissingLocalReference("about_Profiles", uri);
        var service = new OnlineHelpEnrichmentService((reference, _) =>
        {
            Assert.Equal(uri, reference.AbsoluteUri);
            return Task.FromResult(ConceptFixture);
        });
        var result = await service.EnrichAsync(local);
        Assert.True(result.HasOnlineEnrichment);
        Assert.Equal("Use profiles to customize your session.", result.Synopsis);
        Assert.Equal(["Long description", "Inspect the profile"], result.ConceptSections.Select(section => section.Heading));
        Assert.Contains(result.ConceptSections[1].Blocks, block => block.IsCode && block.Text == "$PROFILE\nTest-Path -LiteralPath $PROFILE");
        Assert.DoesNotContain(result.ConceptSections.SelectMany(section => section.Blocks), block => block.Text.Contains("site control"));
        Assert.Same(local, service.EnrichFromHtml(local, ConceptFixture.Replace("about_Profiles", "Login", StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData("about_Foo/../../unrelated")]
    [InlineData("about_*")]
    [InlineData("some-module\\about_Pipelines")]
    public void NonConceptInputCannotBecomeAConceptReference(string name) => Assert.Null(PowerShellConceptTopics.GetReferenceUri(name));

    [Fact]
    public async Task EnrichesPartialHelpWithExamplesDescriptionAndParameterProse()
    {
        var fixturePath = TestPaths.GetFixturePath("get-process-learn.html");
        var html = await File.ReadAllTextAsync(fixturePath);
        var service = new OnlineHelpEnrichmentService((_, _) => Task.FromResult(html));
        var localHelp = new HelpContent(
            "Get-Process",
            "Get-Process",
            "Get-Process",
            "Microsoft.PowerShell.Management",
            "Cmdlet",
            null,
            "Gets the processes on a local computer.",
            [],
            [],
            [
                new HelpParameter("Name", "string[]", "false", "0", "true (ByPropertyName)", "None", "true", ["ProcessName"], []),
                new HelpParameter("Id", "int[]", "true", "Named", "false", "None", "false", ["PID"], [])
            ],
            [],
            [],
            [],
            [],
            [],
            "https://learn.microsoft.com/en-us/powershell/module/microsoft.powershell.management/get-process?view=powershell-7.5",
            "Get-Help cannot find the Help files for this cmdlet on this computer. It is displaying only partial help.",
            IsPartialLocalHelp: true);

        var enriched = await service.EnrichAsync(localHelp);

        Assert.True(enriched.HasOnlineEnrichment);
        Assert.NotEmpty(enriched.DescriptionParagraphs);
        Assert.NotEmpty(enriched.Examples);
        Assert.All(enriched.Examples, static example => Assert.True(example.HasCode));
        Assert.Contains(enriched.Examples, static example => example.Code.Contains("Get-Process", StringComparison.Ordinal));
        Assert.Contains(enriched.Parameters, static parameter =>
            string.Equals(parameter.Name, "Name", StringComparison.OrdinalIgnoreCase)
            && parameter.DescriptionParagraphs.Count > 0);
    }

    [Fact]
    public async Task KeepsExistingExamplesWhenLocalHelpAlreadyHasRenderableExamples()
    {
        const string html = """
        <html><body>
        <h2 id="examples">Examples</h2>
        <h3 id="example-1">Example 1</h3>
        <div>
          <pre><code class="lang-powershell">Get-Process</code></pre>
          <p>Online example.</p>
        </div>
        </body></html>
        """;

        var service = new OnlineHelpEnrichmentService((_, _) => Task.FromResult(html));
        var localHelp = new HelpContent(
            "Get-Process",
            "Get-Process",
            "Get-Process",
            "Microsoft.PowerShell.Management",
            "Cmdlet",
            null,
            "Gets the processes on a local computer.",
            [],
            [],
            [],
            [new HelpExample("Local Example", [], "Get-Process -Id $PID", ["Local remark."])],
            [],
            [],
            [],
            [],
            "https://learn.microsoft.com/en-us/powershell/module/microsoft.powershell.management/get-process?view=powershell-7.5",
            "partial help",
            IsPartialLocalHelp: true);

        var enriched = await service.EnrichAsync(localHelp);

        Assert.False(enriched.HasOnlineEnrichment);
        var example = Assert.Single(enriched.Examples);
        Assert.Equal("Local Example", example.Title);
        Assert.Equal("Get-Process -Id $PID", example.Code);
    }
}
