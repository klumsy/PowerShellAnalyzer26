using System.Text.Json;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Infrastructure;

namespace PowerShellAnalyzer.Tests;

public sealed class WorkspaceSessionStoreTests
{
    [Fact]
    public async Task ProfilesWrittenBeforeCrashRecoveryStillLoadWithTheFeatureOff()
    {
        var token = TestContext.Current.CancellationToken;
        var directory = Directory.CreateTempSubdirectory("psa-session-compatibility-");
        try
        {
            var file = Path.Combine(directory.CreateSubdirectory("Workspace").FullName, "session.json");
            await File.WriteAllTextAsync(file,
                """{"version":1,"session":{"folder":null,"explorerVisible":true,"tabs":[{"title":"Draft.ps1","path":null,"caret":3,"draft":"'kept'","savedTextHash":null}],"activeTab":0}}""",
                token);
            var store = new JsonWorkspaceSessionStore();
            var session = Assert.IsType<WorkspaceSession>(await store.LoadAsync(directory.FullName, token));
            Assert.False(session.CrashRecoveryEnabled);
            Assert.False(session.IsCrashCheckpoint);
            Assert.Null(session.Layout);
            Assert.Equal("'kept'", Assert.Single(session.Tabs).Draft);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData("""{"sidebarWidth":999999,"inspectorWidth":240,"runspaceFraction":0.5,"inspectorVisible":true,"centerMode":0,"editorSplit":false,"primaryEditorFraction":0.5}""")]
    [InlineData("""{"sidebarWidth":"wrong type","unexpected":1}""")]
    [InlineData("""{"sidebarWidth":236,"inspectorWidth":240,"runspaceFraction":0.5,"inspectorVisible":true,"centerMode":99,"editorSplit":false,"primaryEditorFraction":0.5}""")]
    public async Task AnInvalidOptionalLayoutDoesNotDiscardTheSavedDraft(string layout)
    {
        var token = TestContext.Current.CancellationToken;
        var directory = Directory.CreateTempSubdirectory("psa-session-layout-");
        try
        {
            var file = Path.Combine(directory.CreateSubdirectory("Workspace").FullName, "session.json");
            await File.WriteAllTextAsync(file,
                $$"""{"version":1,"session":{"folder":null,"explorerVisible":true,"tabs":[{"title":"Draft.ps1","path":null,"caret":3,"draft":"'kept'","savedTextHash":null}],"activeTab":0,"layout":{{layout}} } }""",
                token);
            var session = Assert.IsType<WorkspaceSession>(await new JsonWorkspaceSessionStore().LoadAsync(directory.FullName, token));
            Assert.Null(session.Layout);
            Assert.Equal("'kept'", Assert.Single(session.Tabs).Draft);
        }
        finally { directory.Delete(recursive: true); }
    }

    [Fact]
    public async Task StagingKeepsPreviousCheckpointUntilCommitAndLeavesNoAbandonedTempFile()
    {
        var token = TestContext.Current.CancellationToken;
        var directory = Directory.CreateTempSubdirectory("psa-session-store-");
        try
        {
            var store = new JsonWorkspaceSessionStore();
            var root = directory.FullName;
            Assert.Null(await store.LoadAsync(root, token));
            var first = new WorkspaceSession(root, true, [new("Scratch.ps1", null, 7, "'first'\r\n", null)], 0);
            using var prepared = await store.PrepareAsync(root, first, token);
            Assert.Null(await store.LoadAsync(root, token));
            prepared.Commit();
            var slot = Path.Combine(root, "Workspace", "session.json");
            var checkpoint = await File.ReadAllBytesAsync(slot, token);
            var second = first with { Tabs = [first.Tabs[0] with { Draft = "new draft" }] };
            using (await store.PrepareAsync(root, second, token))
                Assert.Equal(checkpoint, await File.ReadAllBytesAsync(slot, token));
            Assert.Equal(first.Tabs[0], Assert.Single((await store.LoadAsync(root, token))!.Tabs));
            Assert.Single(Directory.EnumerateFiles(Path.GetDirectoryName(slot)!));
            if (!OperatingSystem.IsWindows())
                Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(slot));

            using var next = await store.PrepareAsync(root, second, token);
            next.Commit();
            Assert.Equal(second.Tabs[0], Assert.Single((await store.LoadAsync(root, token))!.Tabs));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task RefusesInvalidOrOversizedProfilesAndDrafts()
    {
        var token = TestContext.Current.CancellationToken;
        var directory = Directory.CreateTempSubdirectory("psa-session-store-invalid-");
        try
        {
            var root = directory.FullName;
            var store = new JsonWorkspaceSessionStore();
            var session = new WorkspaceSession(root, true,
                [new("Scratch.ps1", null, 0, new string('x', WorkspaceSession.MaxDocumentCharacters + 1), null)], 0);
            await Assert.ThrowsAsync<InvalidDataException>(() => store.PrepareAsync(root, session, token));
            var data = directory.CreateSubdirectory("Workspace");
            var path = Path.Combine(data.FullName, "session.json");
            await File.WriteAllTextAsync(path, """{"version":1,"session":{"unexpected":true}}""", token);
            await Assert.ThrowsAsync<JsonException>(() => store.LoadAsync(root, token));
            await File.WriteAllTextAsync(path, new string(' ', 4 * 1024 * 1024 + 1), token);
            await Assert.ThrowsAsync<InvalidDataException>(() => store.LoadAsync(root, token));
            Assert.Single(data.EnumerateFiles());
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }
}
