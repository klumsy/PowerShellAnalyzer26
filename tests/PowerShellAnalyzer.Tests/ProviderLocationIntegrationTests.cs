using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class ProviderLocationIntegrationTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task LiteralLocationUsesTheNativeCmdletAndPreservesTheNamedDrive()
    {
        var workspace = Directory.CreateTempSubdirectory("psa-provider-locations-");
        try
        {
            var target = workspace.CreateSubdirectory("North Ridge [stage]'").FullName;
            workspace.CreateSubdirectory("North Ridge s'");
            await using var owner = new PowerShellSession("provider-location-owner");
            await using var peer = new PowerShellSession("provider-location-peer");
            var originalProcessDirectory = Directory.GetCurrentDirectory();
            var peerLocation = (await peer.GetPromptInfoAsync(Token)).Location;
            var root = workspace.FullName.Replace("'", "''", StringComparison.Ordinal);
            await ExecuteAsync(owner, $"New-PSDrive -Name Survey -PSProvider FileSystem -Root '{root}' -Scope Global | Out-Null");
            await ExecuteAsync(owner, "function Set-Location { throw 'Do not invoke this shadow' }");
            var survey = Assert.Single(await owner.GetDrivesAsync(Token), entry => entry.Name == "Survey");
            Assert.StartsWith("Survey:", survey.LocationPath, StringComparison.Ordinal);
            Assert.Contains("FileSystem::", survey.LiteralProviderPath, StringComparison.Ordinal);
            var choices = await owner.GetChildrenAsync(survey.LocationPath!, Token);
            var destination = Assert.Single(choices, entry => entry.Name == Path.GetFileName(target));
            Assert.StartsWith("Survey:", destination.LocationPath, StringComparison.Ordinal);
            var context = Assert.IsAssignableFrom<ProviderLocationContext>(owner.CaptureProviderLocationContext());
            var result = await owner.TrySetProviderLocationAsync(context, destination.LocationPath!, Token);
            Assert.Null(result.Error);
            Assert.Equal(destination.LocationPath, result.Path);
            var current = owner.NativeRunspace.SessionStateProxy.Path.CurrentLocation;
            Assert.Equal("Survey", current.Drive.Name);
            Assert.Equal(target, current.ProviderPath);
            Assert.Equal(result.Path, (await owner.GetPromptInfoAsync(Token)).Location);
            Assert.Equal(peerLocation, (await peer.GetPromptInfoAsync(Token)).Location);
            Assert.Equal(originalProcessDirectory, Directory.GetCurrentDirectory());
            var relative = await ExecuteAsync(owner, "(Get-Item -LiteralPath .).Name; @(Get-History).Count");
            Assert.Equal(new object?[] { Path.GetFileName(target), 0 }, relative.OutputObjects);

            var env = Assert.Single(await owner.GetDrivesAsync(Token), entry => entry.Name == "Env");
            context = Assert.IsAssignableFrom<ProviderLocationContext>(owner.CaptureProviderLocationContext());
            var environment = await owner.TrySetProviderLocationAsync(context, env.LocationPath!, Token);
            Assert.Null(environment.Error);
            Assert.Equal("Env", owner.NativeRunspace.SessionStateProxy.Path.CurrentLocation.Drive.Name);
        }
        finally { workspace.Delete(recursive: true); }
    }

    [Fact]
    public async Task StaleCrossSessionBusyAndMissingTargetsDoNotChangeLocation()
    {
        await using var owner = new PowerShellSession("provider-location-guards");
        await using var other = new PowerShellSession("provider-location-stranger");
        var initial = (await owner.GetPromptInfoAsync(Token)).Location;
        var permit = Assert.IsAssignableFrom<ProviderLocationContext>(owner.CaptureProviderLocationContext());
        var destination = Assert.Single(await owner.GetDrivesAsync(Token), item => item.Name == "Env").LocationPath!;
        Assert.Equal(ProviderLocationChange.Unavailable, await other.TrySetProviderLocationAsync(permit, destination, Token));

        var reader = await owner.ExecuteAsync(new("Start-Sleep -Milliseconds 300", AddToHistory: false), Token);
        Assert.Null(owner.CaptureProviderLocationContext());
        await foreach (var _ in reader.ReadAllAsync(Token)) { }
        Assert.Equal(ProviderLocationChange.Unavailable, await owner.TrySetProviderLocationAsync(permit, destination, Token));
        var current = Assert.IsAssignableFrom<ProviderLocationContext>(owner.CaptureProviderLocationContext());
        var missing = Path.Combine(Path.GetTempPath(), $"psa-nonexistent-{Guid.NewGuid():N} [missing]");
        var rejected = await owner.TrySetProviderLocationAsync(current, missing, Token);
        Assert.Null(rejected.Path);
        Assert.Contains("psa-nonexistent-", rejected.Error, StringComparison.Ordinal);
        Assert.Equal(initial, (await owner.GetPromptInfoAsync(Token)).Location);
    }

    private static async Task<ExecutionSummary> ExecuteAsync(PowerShellSession session, string text)
    {
        var reader = await session.ExecuteAsync(new(text, AddToHistory: false), Token);
        ExecutionSummary? result = null;
        await foreach (var item in reader.ReadAllAsync(Token))
        {
            if (item is ExecutionCompletedEvent done) result = done.Summary;
        }
        var completed = Assert.IsType<ExecutionSummary>(result);
        Assert.Empty(completed.Errors);
        return completed;
    }
}
