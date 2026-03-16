using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Application.Services;

namespace PowerShellAnalyzer.Tests;

public sealed class HelpContentCacheTests
{
    private static HelpContent CreateHelp(string query, string commandName, string synopsis) =>
        new(
            query,
            commandName,
            commandName,
            "Microsoft.PowerShell.Management",
            "Cmdlet",
            null,
            synopsis,
            ["Get-Process [-Name] <string[]>"],
            ["Description"],
            [],
            [],
            [],
            [],
            [],
            [],
            "https://learn.microsoft.com/",
            "Raw");

    [Fact]
    public async Task ReusesCachedHelpForEquivalentCommandNames()
    {
        var cache = new HelpContentCache();
        var invocationCount = 0;

        var first = await cache.GetOrAddAsync("Get-Process", _ =>
        {
            invocationCount++;
            return Task.FromResult(CreateHelp("Get-Process", "Get-Process", "synopsis"));
        });

        var second = await cache.GetOrAddAsync(" get-process ", _ =>
        {
            invocationCount++;
            return Task.FromResult(CreateHelp("Get-Process", "Get-Process", "other"));
        });

        Assert.Equal(1, invocationCount);
        Assert.Same(first, second);
    }

    [Fact]
    public async Task RemovesFailedEntriesSoRetriesCanSucceed()
    {
        var cache = new HelpContentCache();
        var invocationCount = 0;

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            cache.GetOrAddAsync("Get-Item", _ =>
            {
                invocationCount++;
                throw new InvalidOperationException("boom");
            }));

        var recovered = await cache.GetOrAddAsync("Get-Item", _ =>
        {
            invocationCount++;
            return Task.FromResult(CreateHelp("Get-Item", "Get-Item", "synopsis"));
        });

        Assert.Equal(2, invocationCount);
        Assert.Equal("Get-Item", recovered.CommandName);
    }
}
