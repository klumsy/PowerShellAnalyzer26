using System.Management.Automation;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class PowerShellHelpTopicsTests
{
    [Theory]
    [InlineData(" Get-Item ", "Get-Item")]
    [InlineData("about_Pipeline_Chain_Operators", "about_Pipeline_Chain_Operators")]
    [InlineData("Psa.Help-Tools\\Get-Relay2", "Psa.Help-Tools\\Get-Relay2")]
    [InlineData("Get-Item -Path .*", null)]
    [InlineData("Get-*", null)]
    [InlineData("..\\Get-Item", null)]
    [InlineData("folder\\nested\\Get-Item", null)]
    [InlineData("Get-Item; Get-Date", null)]
    [InlineData("General PowerShell guidance", null)]
    public void RelatedTopicRecognizesOnlyExactPowerShellTopicNames(string text, string? query)
    {
        var link = new HelpLink(text, null);
        Assert.Equal(query, link.TopicQuery);
        Assert.Equal(query is not null, link.HasLocalTopic);
        Assert.Equal(query is null, link.HasPlainText);
    }

    [Theory]
    [InlineData("https://learn.microsoft.com/powershell/", true)]
    [InlineData("http://localhost/help", true)]
    [InlineData("file:///tmp/readme.html", false)]
    [InlineData("powershell:Read-Host", false)]
    [InlineData("./more-help.html", false)]
    public void RelatedLinksOnlyOfferBrowserActionsForWebAddresses(string uri, bool isWeb) =>
        Assert.Equal(isWeb, new HelpLink("Related topic", uri).HasUri);

    [Fact]
    public void ExamplePresentationOmitsGeneratedBannerAndPromptWithoutEditingCodeOrProse()
    {
        string[] introduction = ["PS >", "Read the relay record before continuing."];
        const string code = "Get-PsaRelay |\n    Format-List";
        var sample = new HelpExample("--- EXAMPLE 12 ---", introduction, code, []);
        Assert.Equal("Example 12", sample.DisplayTitle);
        Assert.Equal(["Read the relay record before continuing."], sample.DisplayIntroduction);
        Assert.Equal(introduction, sample.Introduction);
        Assert.Equal(code, sample.Code);
        Assert.Equal([HelpExampleBlockKind.Explanation, HelpExampleBlockKind.PowerShell], sample.DisplayBlocks.Select(block => block.Kind));
        Assert.False((sample with { Introduction = ["PS>"], Code = "" }).HasRenderableContent);
        Assert.Equal("Example 2: Group results", (sample with { Title = "Example 2: Group results" }).DisplayTitle);
        Assert.Equal("--- See also ---", (sample with { Title = "--- See also ---" }).DisplayTitle);
    }

    [Fact]
    public void EnrichmentKeepsTheVisitPositionAndCannotAcceptAnOlderArticlesScroll()
    {
        var browser = new HelpBrowserViewModel();
        var local = PowerShellConceptTopics.MissingLocalReference("about_Profiles", PowerShellConceptTopics.GetReferenceUri("about_Profiles")!);
        var enriched = local with { HasOnlineEnrichment = true };
        var other = PowerShellConceptTopics.MissingLocalReference("about_Scopes", PowerShellConceptTopics.GetReferenceUri("about_Scopes")!);
        browser.Visit(local);
        browser.RememberArticleOffset(local, 120);
        browser.UpdateVisit(local, enriched);
        browser.RememberArticleOffset(local, 25);
        Assert.Equal(120, browser.ReadArticleOffset(enriched));
        browser.Visit(other);
        Assert.Equal(0, browser.ReadArticleOffset(other));
        Assert.Same(enriched, browser.Navigate(-1));
        Assert.Equal(120, browser.ReadArticleOffset(enriched));
        Assert.Same(other, browser.Navigate(1));
        Assert.Equal(0, browser.ReadArticleOffset(other));
    }

    [Fact]
    public void ParameterJumpPrefersExactNamesAndStopsAfterReadingOrNavigatingElsewhere()
    {
        var browser = new HelpBrowserViewModel();
        var local = PowerShellConceptTopics.MissingLocalReference("about_Profiles", PowerShellConceptTopics.GetReferenceUri("about_Profiles")!);
        var alias = new HelpParameter("Target", "string", "false", "named", "false", "", "false", ["p", "Path"], []);
        var exact = alias with { Name = "Path", Aliases = [] };
        var enriched = local with { Parameters = [alias, exact], HasOnlineEnrichment = true };

        browser.Visit(local, "PATH");
        Assert.Equal(-1, browser.FindPendingParameterIndex(local));
        browser.UpdateVisit(local, enriched);
        browser.RememberArticleOffset(local, 42);
        Assert.Equal(1, browser.FindPendingParameterIndex(enriched));
        browser.RememberArticleOffset(enriched, 125);
        Assert.Equal(-1, browser.FindPendingParameterIndex(enriched));

        browser.Visit(enriched, "P");
        Assert.Equal(0, browser.FindPendingParameterIndex(enriched));
        browser.Visit(enriched, "Ta");
        Assert.Equal(-1, browser.FindPendingParameterIndex(enriched));

        browser.Visit(local, "Path");
        browser.RememberArticleOffset(local, 250);
        browser.UpdateVisit(local, enriched);
        Assert.Equal(-1, browser.FindPendingParameterIndex(enriched));
        Assert.Equal(250, browser.ReadArticleOffset(enriched));
        browser.Visit(enriched, "Path");
        browser.Visit(local with { Query = "other" });
        Assert.Same(enriched, browser.Navigate(-1));
        Assert.Equal(-1, browser.FindPendingParameterIndex(enriched));
        Assert.Equal(250, browser.ReadArticleOffset(enriched));
    }

    [Fact]
    public async Task NativeCatalogIncludesColdModuleCommandsAndLiveAliasesWithoutImportingOrExecutingThem()
    {
        var token = TestContext.Current.CancellationToken;
        using var folder = new TemporaryDirectory();
        var path = Path.Combine(folder.Path, "PsaHelpRelay.psm1");
        var localized = Directory.CreateDirectory(Path.Combine(folder.Path, "en-US")).FullName;
        await File.WriteAllTextAsync(Path.Combine(localized, "about_PsaRelay.help.txt"), """
            TOPIC
                about_PsaRelay

            SHORT DESCRIPTION
                Introduces the local relay fixture.

            LONG DESCRIPTION
                An operator can compare the current relay with the cached one.
            """, token);
        await File.WriteAllTextAsync(path, """
            function Get-PsaHelpRelay {
                <#
                .SYNOPSIS
                Reports the cached relay status.
                .EXAMPLE
                Get-PsaHelpRelay
                #>
                throw 'Topic discovery or lookup executed the command'
            }
            Export-ModuleMember -Function Get-PsaHelpRelay
            """, token);
        await using var session = new PowerShellSession("help-catalog");
        await using var peer = new PowerShellSession("help-peer");
        var quoted = "'" + path.Replace("'", "''", StringComparison.Ordinal) + "'";
        await RunAsync(session, $"Microsoft.PowerShell.Core\\Import-Module {quoted} -ErrorAction Stop; " +
            "Set-Alias -Name psarelay -Value Get-PsaHelpRelay -Scope Global", token);
        var before = await RunAsync(session, "@(Microsoft.PowerShell.Core\\Get-Module).Name", token);
        var topics = await session.ListHelpTopicsAsync(token);
        var after = await RunAsync(session, "@(Microsoft.PowerShell.Core\\Get-Module).Name", token);
        Assert.Equal(before.Order(), after.Order());
        Assert.Contains(topics, item => item is { Name: "Get-Date", Kind: "Cmdlet", Source: "Microsoft.PowerShell.Utility" });
        Assert.Contains(topics, item => item is { Name: "psarelay", Kind: "Alias", Source: "Get-PsaHelpRelay" });
        Assert.Contains(topics, item => item is { Name: "about_Pipelines", IsConcept: true });
        var thirdParty = Assert.Single(topics, item => item.Name == "Get-PsaHelpRelay");
        Assert.Equal("PsaHelpRelay\\Get-PsaHelpRelay", thirdParty.LookupName);
        var article = await session.GetHelpAsync(thirdParty.LookupName, token);
        Assert.Equal("Reports the cached relay status.", article.Synopsis);
        Assert.Equal("Get-PsaHelpRelay", Assert.Single(article.Examples).Code.Trim());
        Assert.Contains(topics, item => item is { Name: "about_PsaRelay", Kind: "Concept", Source: "Local help" });
        var localConcept = await session.GetHelpAsync("about_PsaRelay", token);
        Assert.False(localConcept.IsPartialLocalHelp);
        Assert.Null(localConcept.OnlineHelpUri);
        Assert.Contains("compare the current relay", localConcept.RawText);
        Assert.DoesNotContain(await peer.ListHelpTopicsAsync(token), item => item.Name == "psarelay" || item.Name == "Get-PsaHelpRelay");
        await Assert.ThrowsAsync<RuntimeException>(() => session.GetHelpAsync("Get-*", token));
    }

    [Fact]
    public async Task NativeHelpPrefersAWebLinkOverDeclaredHelpUriAndNeverOffersNonWebAddresses()
    {
        await using var session = new PowerShellSession("help-web-uri");
        var token = TestContext.Current.CancellationToken;
        await RunAsync(session, """
            function Get-PsaLinkedDocs {
                <#
                .SYNOPSIS
                Reads an observation.
                .LINK
                https://docs.example.test/primary
                #>
                [CmdletBinding(HelpUri = 'https://docs.example.test/backup')]
                param()
                throw 'Help must not execute this command.'
            }
            function Get-PsaFileDocs {
                <#
                .SYNOPSIS
                Reads a local note.
                .LINK
                file:///tmp/psa-notes.html
                #>
                [CmdletBinding()]
                param()
                throw 'Help must not execute this command.'
            }
            """, token);
        Assert.Equal("https://docs.example.test/primary", (await session.GetHelpAsync("Get-PsaLinkedDocs", token)).OnlineHelpUri);
        Assert.Null((await session.GetHelpAsync("Get-PsaFileDocs", token)).OnlineHelpUri);
    }

    [Fact]
    public async Task MissingValidConceptRetainsAnExactOnlineReferenceAndAnOfflineExplanation()
    {
        await using var session = new PowerShellSession("missing-concept");
        var result = await session.GetHelpAsync("about_PsaTestConcept", TestContext.Current.CancellationToken);
        Assert.True(result.IsPartialLocalHelp);
        Assert.Equal("https://learn.microsoft.com/powershell/module/microsoft.powershell.core/about/about_psatestconcept", result.OnlineHelpUri);
        Assert.Contains("not installed locally", result.Synopsis);
    }

    private static async Task<string[]> RunAsync(PowerShellSession session, string script, CancellationToken token)
    {
        var events = await session.ExecuteAsync(new ExecutionRequest(script), token);
        await foreach (var item in events.ReadAllAsync(token))
        {
            if (item is not ExecutionCompletedEvent completed) continue;
            Assert.Empty(completed.Summary.Errors);
            return completed.Summary.OutputObjects.Select(static value => value?.ToString() ?? string.Empty).ToArray();
        }
        throw new InvalidOperationException("PowerShell did not finish the fixture command.");
    }

    private sealed class TemporaryDirectory : IDisposable
    {
        public string Path { get; } = Directory.CreateTempSubdirectory("psa-help-catalog-").FullName;
        public void Dispose() => Directory.Delete(Path, recursive: true);
    }
}
