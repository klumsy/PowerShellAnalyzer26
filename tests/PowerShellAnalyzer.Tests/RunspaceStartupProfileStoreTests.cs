using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Infrastructure;

namespace PowerShellAnalyzer.Tests;

public sealed class RunspaceStartupProfileStoreTests
{
    [Fact]
    public async Task TheDefaultIsOffAndSavesCannotOverwriteANewerRevision()
    {
        var root = Directory.CreateTempSubdirectory("psa-startup-profile-store-");
        var token = TestContext.Current.CancellationToken;
        var store = new JsonRunspaceProfileStore();
        try
        {
            var initial = await store.LoadAsync(root.FullName, token);
            Assert.Equal(RunspaceStartupProfile.Default, initial);
            const string script = "function Prompt { 'OPS>' }\r\n$profileSignal = 30\n";
            await store.SaveAsync(root.FullName, initial with { Enabled = true, ScriptText = script }, token);
            var read = await store.LoadAsync(root.FullName, token);
            Assert.True(read.Enabled);
            Assert.Equal(script, read.ScriptText);
            Assert.NotEqual(Guid.Empty, read.Revision);
            await Assert.ThrowsAsync<InvalidOperationException>(() => store.SaveAsync(root.FullName, initial, token));
            Assert.Equal(read, await store.LoadAsync(root.FullName, token));
        }
        finally { root.Delete(recursive: true); }
    }

    [Fact]
    public async Task InvalidProfilesAreRejectedWithoutReplacingTheStoredSource()
    {
        var root = Directory.CreateTempSubdirectory("psa-startup-profile-invalid-");
        var token = TestContext.Current.CancellationToken;
        var store = new JsonRunspaceProfileStore();
        try
        {
            var dir = Directory.CreateDirectory(Path.Combine(root.FullName, "Runspaces"));
            var file = Path.Combine(dir.FullName, "startup-profile.json");
            await File.WriteAllTextAsync(file, "{\"version\":2}", token);
            await Assert.ThrowsAsync<InvalidDataException>(() => store.LoadAsync(root.FullName, token));
            await Assert.ThrowsAsync<InvalidDataException>(() => store.SaveAsync(root.FullName, RunspaceStartupProfile.Default, token));
            Assert.Equal("{\"version\":2}", await File.ReadAllTextAsync(file, token));
            await Assert.ThrowsAsync<InvalidDataException>(() => store.SaveAsync(root.FullName,
                RunspaceStartupProfile.Default with { Enabled = true, ScriptText = "" }, token));
        }
        finally { root.Delete(recursive: true); }
    }
}
