using System.Management.Automation;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class PowerShellHelpTopicsTests
{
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
