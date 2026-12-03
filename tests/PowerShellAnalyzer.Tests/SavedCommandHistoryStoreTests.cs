using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Infrastructure;

namespace PowerShellAnalyzer.Tests;

public sealed class SavedCommandHistoryStoreTests
{
    [Fact]
    public async Task SavedCommandsRoundTripExactTextAndDisablingClearsThePublishedAndAbandonedCopies()
    {
        var token = TestContext.Current.CancellationToken;
        var profile = Directory.CreateTempSubdirectory("psa-saved-command-store-");
        try
        {
            var store = new JsonSavedCommandHistoryStore();
            Assert.False((await store.LoadAsync(profile.FullName, token)).Enabled);
            Assert.Empty(profile.EnumerateFiles());
            const string command = "$(\r\n  'Qu\u00e9bec'; 'Notes'\r\n)\r\n";
            var state = new SavedCommandHistory(true, []).Record(command, "Telemetry").Record("$sample", "Other");
            await store.SaveAsync(profile.FullName, state, token);
            var path = Path.Combine(profile.FullName, "command-history.json");
            var restored = await store.LoadAsync(profile.FullName, token);
            Assert.True(restored.Enabled);
            Assert.Equal(state.Commands, restored.Commands.ToArray());
            if (!OperatingSystem.IsWindows()) Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(path));
            var abandoned = Path.Combine(profile.FullName, $".command-history-{Guid.NewGuid():N}.tmp");
            await File.WriteAllTextAsync(abandoned, command, token);

            await store.SaveAsync(profile.FullName, SavedCommandHistory.Disabled, token);
            Assert.False(File.Exists(abandoned));
            Assert.DoesNotContain("Telemetry", await File.ReadAllTextAsync(path, token));
            var retained = await store.LoadAsync(profile.FullName, token);
            Assert.False(retained.Enabled);
            Assert.Empty(retained.Commands);
        }
        finally { profile.Delete(recursive: true); }
    }

    [Fact]
    public void SavedCommandsAreBoundedDeduplicatedAndRespectTheLeadingSpaceRule()
    {
        var state = new SavedCommandHistory(true, []);
        Assert.Same(state, state.Record(" Write-Output 'excluded'", "scope"));
        Assert.Same(state, state.Record("\tWrite-Output 'excluded'", "scope"));
        Assert.Same(state, state.Record("Write-Output '\ud800'", "scope"));
        Assert.Same(state, state.Record(new string('x', SavedCommandHistory.MaximumCommandLength + 1), "scope"));
        for (var index = 0; index < 300; index++) state = state.Record($"'{index}'", "scope");
        Assert.Equal(SavedCommandHistory.MaximumCommands, state.Commands.Count);
        Assert.Equal("'299'", state.Commands[0].Text);
        Assert.Equal("'100'", state.Commands[^1].Text);
        state = state.Record("'123'", "scope");
        Assert.Equal("'123'", state.Commands[0].Text);
        Assert.Single(state.Commands, entry => entry.Text == "'123'");
        Assert.Equal(2, state.Record("'123'", "different scope").Commands.Count(entry => entry.Text == "'123'"));
        for (var index = 0; index < 12; index++) state = state.Record(new string((char)('a' + index), 8192), "scope");
        Assert.Equal(4, state.Commands.Count);
        Assert.Equal(SavedCommandHistory.MaximumTotalCharacters, state.Commands.Sum(entry => entry.Text.Length));
    }

    [Fact]
    public async Task StoreRefusesInvalidAndDisabledPayloadsRatherThanPublishingThem()
    {
        var token = TestContext.Current.CancellationToken;
        var profile = Directory.CreateTempSubdirectory("psa-invalid-command-store-");
        try
        {
            var store = new JsonSavedCommandHistoryStore();
            await Assert.ThrowsAsync<InvalidDataException>(() => store.SaveAsync(profile.FullName, new(false, [new("'private'", "Console")]), token));
            await Assert.ThrowsAsync<InvalidDataException>(() => store.SaveAsync(profile.FullName, new(true, [new(" leading-space", "Console")]), token));
            Assert.Empty(profile.EnumerateFiles());
            var path = Path.Combine(profile.FullName, "command-history.json");
            await File.WriteAllTextAsync(path, """{"version":2,"history":{"enabled":true,"commands":[]}}""", token);
            await Assert.ThrowsAsync<InvalidDataException>(() => store.LoadAsync(profile.FullName, token));
            await File.WriteAllTextAsync(path, new string(' ', 320 * 1024 + 1), token);
            await Assert.ThrowsAsync<InvalidDataException>(() => store.LoadAsync(profile.FullName, token));
        }
        finally { profile.Delete(recursive: true); }
    }
}
