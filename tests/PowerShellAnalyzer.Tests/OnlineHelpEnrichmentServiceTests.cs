using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Application.Services;

namespace PowerShellAnalyzer.Tests;

public sealed class OnlineHelpEnrichmentServiceTests
{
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
