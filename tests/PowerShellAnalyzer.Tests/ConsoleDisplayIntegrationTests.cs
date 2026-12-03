using System.Management.Automation;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class ConsoleDisplayIntegrationTests
{
    internal const string Sample = """
        [pscustomobject]@{
            Station = 'North Pier'
            Reading = 24
            Description = 'Inspection completed after replacing all three sensor assemblies.'
        }
        """;
    internal const string Geometry = "'$width=' + $Host.UI.RawUI.BufferSize.Width + '/' + $Host.UI.RawUI.WindowSize.Width";
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task WidthChangesRealNativeFormattingButNotTheCapturedObject()
    {
        await using var session = new PowerShellSession("console-display-width");
        var narrow = await RunAsync(session, Sample, 42);
        var wide = await RunAsync(session, Sample, 140);
        Assert.DoesNotContain("sensor assemblies.", Formatted(narrow), StringComparison.Ordinal);
        Assert.Contains("sensor assemblies.", Formatted(wide), StringComparison.Ordinal);
        foreach (var events in new[] { narrow, wide })
        {
            var value = Assert.IsType<PSObject>(Assert.Single(Summary(events).OutputObjects));
            Assert.Equal("Inspection completed after replacing all three sensor assemblies.", value.Properties["Description"].Value);
            Assert.Equal(24, value.Properties["Reading"].Value);
        }
    }

    [Theory]
    [InlineData(1, 24)]
    [InlineData(96, 96)]
    [InlineData(9999, 512)]
    public async Task GeometryIsBoundedAndDoesNotLeakIntoTheNextRunOrPeer(int requested, int expected)
    {
        await using var session = new PowerShellSession("console-display-owner");
        await using var peer = new PowerShellSession("console-display-peer");
        Assert.Equal($"$width={expected}/{expected}", Assert.Single(Summary(await RunAsync(session, Geometry, requested)).OutputObjects));
        Assert.Equal("$width=200/200", Assert.Single(Summary(await RunAsync(peer, Geometry)).OutputObjects));
        Assert.Equal("$width=200/200", Assert.Single(Summary(await RunAsync(session, Geometry)).OutputObjects));
    }

    [Fact]
    public async Task ExplicitScriptGeometryChangesStillTakeEffectAndPersist()
    {
        await using var session = new PowerShellSession("console-display-script-settings");
        var script = Geometry + "\n" + """
            $Host.UI.RawUI.BufferSize = [System.Management.Automation.Host.Size]::new(158, 9000)
            $Host.UI.RawUI.WindowSize = [System.Management.Automation.Host.Size]::new(140, 60)
            """ + "\n" + Geometry;
        Assert.Equal(new object[] { "$width=48/48", "$width=158/140" },
            Summary(await RunAsync(session, script, 48)).OutputObjects);
        Assert.Equal("$width=158/140", Assert.Single(Summary(await RunAsync(session, Geometry)).OutputObjects));
    }

    [Fact]
    public async Task StoppingAWaitingCommandClearsItsTemporaryWidth()
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        await using var session = new PowerShellSession("console-display-stop");
        var reader = await session.ExecuteAsync(new("$null = Read-Host 'wait for stop'")
            { ConsoleOutputColumns = 60, AllowHostInteraction = true }, timeout.Token);
        var prompted = false;
        await foreach (var item in reader.ReadAllAsync(timeout.Token))
        {
            if (item is HostPromptRequestedEvent)
            {
                prompted = true;
                await session.StopAsync();
            }
        }
        Assert.True(prompted);
        Assert.Equal("$width=200/200", Assert.Single(Summary(await RunAsync(session, Geometry)).OutputObjects));
    }

    private static async Task<IReadOnlyList<SessionEvent>> RunAsync(PowerShellSession session, string script, int? width = null)
    {
        var reader = await session.ExecuteAsync(new(script) { ConsoleOutputColumns = width }, Token);
        var items = new List<SessionEvent>();
        await foreach (var item in reader.ReadAllAsync(Token)) items.Add(item);
        return items;
    }

    private static ExecutionSummary Summary(IReadOnlyList<SessionEvent> events)
    {
        var summary = Assert.Single(events.OfType<ExecutionCompletedEvent>()).Summary;
        Assert.Empty(summary.Errors);
        return summary;
    }

    private static string Formatted(IEnumerable<SessionEvent> events) =>
        string.Concat(events.OfType<ConsoleTextReceivedEvent>().Select(item => item.Text));
}
