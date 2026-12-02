using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Infrastructure;

namespace PowerShellAnalyzer.Tests;

public sealed class DebuggerWatchWorkspaceStoreTests
{
    [Fact]
    public async Task StoresOnlyDefinitionsInAnOwnerOnlyFileAndForgetsInterruptedCopies()
    {
        var token = TestContext.Current.CancellationToken;
        var root = Directory.CreateTempSubdirectory("psa-watch-profile-store-");
        try
        {
            var store = new JsonDebuggerWatchWorkspaceStore();
            var source = Path.Combine(root.FullName, "Survey.ps1");
            var workspace = new DebuggerWatchWorkspace([
                new("runspace1", false, [new("$threshold", false, 0), new("$active", true, null)]),
                new(source, true, [new("$config['North']", true, 0)])
            ]);
            Assert.Null(await store.LoadAsync(root.FullName, token));
            await store.SaveAsync(root.FullName, workspace, token);
            var restored = Assert.IsType<DebuggerWatchWorkspace>(await store.LoadAsync(root.FullName, token));
            Assert.Equal(workspace.Contexts.Select(row => (row.Key, row.PrivateScript)),
                restored.Contexts.Select(row => (row.Key, row.PrivateScript)));
            Assert.All(workspace.Contexts.Zip(restored.Contexts), pair => Assert.Equal(pair.First.Watches, pair.Second.Watches));
            var directory = Path.Combine(root.FullName, "Workspace");
            var path = Path.Combine(directory, "watch-expressions.json");
            var orphan = Path.Combine(directory, $".watch-expressions-{Guid.NewGuid():N}.tmp");
            var unrelated = Path.Combine(directory, ".watch-expressions-keep.tmp");
            if (!OperatingSystem.IsWindows())
                Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(path));
            await File.WriteAllTextAsync(orphan, "interrupted private snapshot", token);
            await File.WriteAllTextAsync(unrelated, "not created by this store", token);
            await store.ForgetAsync(root.FullName, token);
            Assert.False(File.Exists(orphan));
            Assert.True(File.Exists(unrelated));
            Assert.Null(await store.LoadAsync(root.FullName, token));
        }
        finally { root.Delete(recursive: true); }
    }

    [Fact]
    public async Task RejectsDuplicateContextsAndPinsBeforeReplacingSavedMetadata()
    {
        var token = TestContext.Current.CancellationToken;
        var root = Directory.CreateTempSubdirectory("psa-watch-profile-invalid-");
        try
        {
            var store = new JsonDebuggerWatchWorkspaceStore();
            var first = new SavedWatchContext("runspace1", false, [new("$first", true, 0)]);
            await store.SaveAsync(root.FullName, new([first]), token);
            await Assert.ThrowsAsync<InvalidDataException>(() => store.SaveAsync(root.FullName,
                new([first, first]), token));
            await Assert.ThrowsAsync<InvalidDataException>(() => store.SaveAsync(root.FullName,
                new([first with { Watches = [new("$first", true, 0), new("$second", false, 0)] }]), token));
            var restored = Assert.IsType<DebuggerWatchWorkspace>(await store.LoadAsync(root.FullName, token));
            Assert.Equal("$first", Assert.Single(Assert.Single(restored.Contexts).Watches).Expression);
        }
        finally { root.Delete(recursive: true); }
    }
}
