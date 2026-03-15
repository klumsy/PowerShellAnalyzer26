using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Application.Services;

namespace PowerShellAnalyzer.Tests;

public sealed class HelpContentCacheTests
{
    [Fact]
    public async Task ReusesCachedHelpForEquivalentCommandNames()
    {
        var cache = new HelpContentCache();
        var invocationCount = 0;

        var first = await cache.GetOrAddAsync("Get-Process", _ =>
        {
            invocationCount++;
            return Task.FromResult(new HelpContent("Get-Process", "synopsis", "<html>rich</html>", "full", "detailed", "concise", "examples"));
        });

        var second = await cache.GetOrAddAsync(" get-process ", _ =>
        {
            invocationCount++;
            return Task.FromResult(new HelpContent("Get-Process", "other", "<html>other</html>", "other", "other", "other", "other"));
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
            return Task.FromResult(new HelpContent("Get-Item", "synopsis", "<html>rich</html>", "full", "detailed", "concise", "examples"));
        });

        Assert.Equal(2, invocationCount);
        Assert.Equal("Get-Item", recovered.CommandName);
    }
}
