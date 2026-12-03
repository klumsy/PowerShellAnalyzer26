using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Application.Services;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class ProviderHelpTests
{
    internal const string EnvironmentQuery = @"provider:Microsoft.PowerShell.Core\Environment";
    internal const string EnvironmentArticle = """
        <html><body><main>
        <h1>about_Environment_Provider</h1>
        <h2 id="short-description">Short description</h2>
        <p>PowerShell exposes environment variables through the Environment provider.</p>
        <h2>Reading an environment variable</h2>
        <p>Use a literal name to address one variable.</p>
        <pre><code class="lang-powershell">Get-Item -LiteralPath Env:HOME</code></pre>
        </main></body></html>
        """;
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("provider:FileSystem", "FileSystem")]
    [InlineData("Provider: Microsoft.PowerShell.Core\\Environment", "Microsoft.PowerShell.Core\\Environment")]
    [InlineData("provider:*", null)]
    [InlineData("provider:..\\Environment", null)]
    [InlineData("provider:Env:/item", null)]
    [InlineData("provider:FileSystem; Get-Date", null)]
    [InlineData("provider:Module\\Nested\\FileSystem", null)]
    public void ProviderHelpIsAnExactNamespaceNotAPathOrPipeline(string query, string? lookup) =>
        Assert.Equal(lookup, PowerShellProviderTopics.ReadLookup(query));

    [Fact]
    public async Task RegisteredProviderHelpReportsMetadataWithoutReadingItemsOrLoadingModules()
    {
        await using var session = new PowerShellSession("registered-provider-help");
        var before = await ExecuteAsync(session, "(Get-Location).Path; @(Get-Module).Name");
        var topics = await session.ListHelpTopicsAsync(Token);
        var row = Assert.Single(topics, item => item is { Kind: "Provider", Name: "Environment" });
        Assert.Equal(EnvironmentQuery, row.LookupName);
        var content = await session.GetHelpAsync(row.LookupName, Token);
        Assert.Equal("Provider", content.CommandType);
        Assert.Equal("Environment", content.CommandName);
        Assert.Equal("Microsoft.PowerShell.Core", content.ModuleName);
        Assert.Equal("https://learn.microsoft.com/powershell/module/microsoft.powershell.core/about/about_environment_provider", content.OnlineHelpUri);
        Assert.Contains("Drives: Env:", Assert.Single(content.ConceptSections).Blocks.Select(part => part.Text));
        Assert.Contains("Capabilities: ShouldProcess", content.ConceptSections[0].Blocks.Select(part => part.Text));
        Assert.Equal(before, await ExecuteAsync(session, "(Get-Location).Path; @(Get-Module).Name"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => session.GetHelpAsync(@"provider:NotTheModule\Environment", Token));
    }

    [Fact]
    public async Task NativeLocalArticleFromAnImportedProviderStaysLocalToTheOwningRunspace()
    {
        var folder = Directory.CreateTempSubdirectory("psa-provider-help-");
        try
        {
            var assembly = Path.Combine(folder.FullName, "PsaArchiveShelf.dll");
            var escaped = "'" + assembly.Replace("'", "''", StringComparison.Ordinal) + "'";
            var code = $$"""
                Add-Type -OutputAssembly {{escaped}} -ErrorAction Stop -TypeDefinition @'
                using System.Management.Automation.Provider;
                [CmdletProvider("PsaArchiveShelf", ProviderCapabilities.None)]
                public sealed class PsaArchiveShelfProvider : DriveCmdletProvider { }
                '@
                Import-Module -Name {{escaped}} -ErrorAction Stop
                """;
            await File.WriteAllTextAsync(assembly + "-Help.xml", """
                <helpItems xmlns="http://msh" schema="maml">
                  <providerHelp>
                    <Name>PsaArchiveShelf</Name>
                    <Synopsis>Read the archive shelf reference.</Synopsis>
                    <DetailedDescription><para>The shelf describes yesterday's inventory.</para></DetailedDescription>
                  </providerHelp>
                </helpItems>
                """, Token);

            await using var session = new PowerShellSession("custom-provider-help");
            await using var peer = new PowerShellSession("provider-help-peer");
            await ExecuteAsync(session, code);
            var topic = Assert.Single(await session.ListHelpTopicsAsync(Token), item => item.Name == "PsaArchiveShelf" && item.Kind == "Provider");
            var article = await session.GetHelpAsync(topic.LookupName, Token);
            Assert.Equal("Read the archive shelf reference.", article.Synopsis);
            Assert.Contains("The shelf describes yesterday's inventory.", article.DescriptionParagraphs);
            Assert.False(article.IsPartialLocalHelp);
            Assert.Null(article.OnlineHelpUri);
            Assert.DoesNotContain(await peer.ListHelpTopicsAsync(Token), item => item.Name == topic.Name);
            await Assert.ThrowsAsync<InvalidOperationException>(() => peer.GetHelpAsync(topic.LookupName, Token));
            await ExecuteAsync(session, "Remove-Module PsaArchiveShelf");
            await Assert.ThrowsAsync<InvalidOperationException>(() => session.GetHelpAsync(topic.LookupName, Token));
        }
        finally
        {
            try { folder.Delete(recursive: true); }
            catch (IOException) when (OperatingSystem.IsWindows()) { /* The loaded test DLL can remain mapped until testhost exits. */ }
        }
    }

    [Fact]
    public async Task OnlineProviderArticleAddsNativeSectionsAndCodeWithoutReplacingLocalMetadata()
    {
        var reference = PowerShellProviderTopics.Reference("Environment", "Microsoft.PowerShell.Core")!.Value;
        var details = new ConceptHelpSection("In this runspace", [new("Drives: Env:", false)]);
        var local = PowerShellConceptTopics.MissingLocalReference("Environment", reference.Uri) with
        {
            ModuleName = "Microsoft.PowerShell.Core", CommandType = "Provider", Query = EnvironmentQuery, ConceptSections = [details]
        };
        var fetches = 0;
        var service = new OnlineHelpEnrichmentService((uri, _) =>
        {
            fetches++;
            Assert.Equal(reference.Uri, uri.AbsoluteUri);
            return Task.FromResult(EnvironmentArticle);
        });
        var article = await service.EnrichAsync(local, Token);
        Assert.True(article.HasOnlineEnrichment);
        Assert.Same(details, article.ConceptSections[0]);
        Assert.Contains(article.ConceptSections.SelectMany(section => section.Blocks), block =>
            block is { IsCode: true, Text: "Get-Item -LiteralPath Env:HOME" });
        Assert.Same(local, service.EnrichFromHtml(local, EnvironmentArticle.Replace("about_Environment_Provider", "about_Alias_Provider", StringComparison.Ordinal)));
        var unknown = local with { ModuleName = "PsaNotCore" };
        Assert.Same(unknown, await service.EnrichAsync(unknown, Token));
        Assert.Equal(1, fetches);
    }

    private static async Task<string[]> ExecuteAsync(PowerShellSession session, string script)
    {
        var reader = await session.ExecuteAsync(new(script), Token);
        await foreach (var item in reader.ReadAllAsync(Token))
        {
            if (item is not ExecutionCompletedEvent complete) continue;
            Assert.Empty(complete.Summary.Errors);
            return complete.Summary.OutputObjects.Select(item => item?.ToString() ?? string.Empty).ToArray();
        }
        throw new InvalidOperationException("The test pipeline did not finish.");
    }
}
