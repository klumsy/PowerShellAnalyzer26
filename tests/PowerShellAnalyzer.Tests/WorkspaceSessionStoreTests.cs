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
            Assert.Null(session.Explorer);
            Assert.Equal("'kept'", Assert.Single(session.Tabs).Draft);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData("""{"expanded":["../Escape"],"selected":null,"selectedIsDirectory":false}""")]
    [InlineData("""{"expanded":["/absolute"],"selected":null,"selectedIsDirectory":false}""")]
    [InlineData("""{"expanded":["outer/../escape"],"selected":null,"selectedIsDirectory":false}""")]
    [InlineData("""{"expanded":[],"selected":"C:\\outside","selectedIsDirectory":false}""")]
    [InlineData("""{"expanded":["same","same"],"selected":null,"selectedIsDirectory":false}""")]
    [InlineData("""{"expanded":{"bogus":1},"selected":null,"selectedIsDirectory":false}""")]
    [InlineData("""{"expanded":null,"selected":null,"selectedIsDirectory":false}""")]
    public async Task InvalidExplorerHintsDoNotBlockDraftRecovery(string explorer)
    {
        var token = TestContext.Current.CancellationToken;
        var root = Directory.CreateTempSubdirectory("psa-invalid-explorer-session-");
        try
        {
            var path = Path.Combine(root.CreateSubdirectory("Workspace").FullName, "session.json");
            await File.WriteAllTextAsync(path,
                $$"""{"version":1,"session":{"folder":null,"explorerVisible":true,"tabs":[{"title":"Draft.ps1","path":null,"caret":0,"draft":"kept","savedTextHash":null}],"activeTab":0,"explorer":{{explorer}} } }""", token);
            var restored = Assert.IsType<WorkspaceSession>(await new JsonWorkspaceSessionStore().LoadAsync(root.FullName, token));
            Assert.Null(restored.Explorer);
            Assert.Equal("kept", Assert.Single(restored.Tabs).Draft);
        }
        finally { root.Delete(recursive: true); }
    }

    [Fact]
    public void ExplorerHintsCapDepthCountAndCombinedLength()
    {
        Assert.False(WorkspaceExplorerState.IsRoute(string.Join('/', Enumerable.Repeat("deep", 17))));
        Assert.False(new WorkspaceExplorerState(Enumerable.Range(1, 49).Select(value => $"root{value}").ToArray(), null, false).IsUsable());
        Assert.False(new WorkspaceExplorerState(Enumerable.Range(1, 48).Select(value => new string('x', 200) + value).ToArray(), null, false).IsUsable());
        Assert.True(new WorkspaceExplorerState(["Source", "Source/Sub folder"], "Source/Sub folder/R\u00e9sum\u00e9.ps1", false).IsUsable());
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("[0]")]
    [InlineData("[1,1]")]
    [InlineData("[9999999]")]
    [InlineData("""["wrong type"]""")]
    public async Task InvalidBookmarkHintsDoNotBlockDraftRecovery(string lines)
    {
        var token = TestContext.Current.CancellationToken;
        var root = Directory.CreateTempSubdirectory("psa-invalid-bookmark-session-");
        try
        {
            var path = Path.Combine(root.CreateSubdirectory("Workspace").FullName, "session.json");
            var hash = new string('A', 64);
            await File.WriteAllTextAsync(path,
                $$$"""{"version":1,"session":{"folder":null,"explorerVisible":true,"tabs":[{"title":"Draft.ps1","path":null,"caret":0,"draft":"kept","savedTextHash":null,"bookmarks":{"sourceHash":"{{{hash}}}","lines":{{{lines}}} }}],"activeTab":0}}""", token);
            var session = Assert.IsType<WorkspaceSession>(await new JsonWorkspaceSessionStore().LoadAsync(root.FullName, token));
            var tab = Assert.Single(session.Tabs);
            Assert.Equal("kept", tab.Draft);
            Assert.Null(tab.Bookmarks);
        }
        finally { root.Delete(recursive: true); }
    }

    [Fact]
    public async Task ExplorerRestoreListingDoesNotPublishAPartialDirectory()
    {
        var token = TestContext.Current.CancellationToken;
        var root = Directory.CreateTempSubdirectory("psa-explorer-restore-size-");
        try
        {
            var branch = root.CreateSubdirectory("Jobs").FullName;
            await File.WriteAllTextAsync(Path.Combine(branch, "Job1.ps1"), "'one'", token);
            await File.WriteAllTextAsync(Path.Combine(branch, "Job2.ps1"), "'two'", token);
            var service = new WorkspaceFileService();
            Assert.Null(await service.ReadExplorerRestoreEntriesAsync(root.FullName, branch, 1, token));
            var complete = await service.ReadExplorerRestoreEntriesAsync(root.FullName, branch, 2, token);
            Assert.Equal(["Job1.ps1", "Job2.ps1"], complete!.Select(entry => entry.Name));
            Assert.Equal(2, (await service.GetEntriesAsync(branch, token)).Count);
        }
        finally { root.Delete(recursive: true); }
    }

    [Theory]
    [InlineData("null")]
    [InlineData("""[{"offset":-1,"kind":0}]""")]
    [InlineData("""[{"offset":1,"kind":999}]""")]
    [InlineData("""[{"offset":1,"kind":0},{"offset":1,"kind":0}]""")]
    public async Task InvalidFoldHintsDoNotBlockDraftRecovery(string anchors)
    {
        var token = TestContext.Current.CancellationToken;
        var root = Directory.CreateTempSubdirectory("psa-invalid-fold-session-");
        try
        {
            var path = Path.Combine(root.CreateSubdirectory("Workspace").FullName, "session.json");
            var hash = new string('A', 64);
            await File.WriteAllTextAsync(path,
                $$$"""{"version":1,"session":{"folder":null,"explorerVisible":true,"tabs":[{"title":"Draft.ps1","path":null,"caret":0,"draft":"kept","savedTextHash":null,"folds":{"sourceHash":"{{{hash}}}","primary":{{{anchors}}},"secondary":[]}}],"activeTab":0}}""", token);
            var session = Assert.IsType<WorkspaceSession>(await new JsonWorkspaceSessionStore().LoadAsync(root.FullName, token));
            var tab = Assert.Single(session.Tabs);
            Assert.Equal("kept", tab.Draft);
            Assert.Null(tab.Folds);
        }
        finally { root.Delete(recursive: true); }
    }

    [Theory]
    [InlineData("false")]
    [InlineData("""{"caret":5,"anchor":-1,"active":5,"horizontalOffset":0,"verticalOffset":0}""")]
    [InlineData("""{"caret":0,"anchor":0,"active":0,"horizontalOffset":"NaN","verticalOffset":0}""")]
    [InlineData("""{"caret":0,"anchor":0,"active":0,"horizontalOffset":0,"verticalOffset":999999999}""")]
    public async Task AnInvalidEditorViewDoesNotDiscardTheSavedDraft(string pane)
    {
        var token = TestContext.Current.CancellationToken;
        var root = Directory.CreateTempSubdirectory("psa-invalid-editor-view-");
        try
        {
            var path = Path.Combine(root.CreateSubdirectory("Workspace").FullName, "session.json");
            var hash = new string('A', 64);
            await File.WriteAllTextAsync(path,
                $$$"""{"version":1,"session":{"folder":null,"explorerVisible":true,"tabs":[{"title":"Draft.ps1","path":null,"caret":0,"draft":"kept","savedTextHash":null,"editorView":{"sourceHash":"{{{hash}}}","primary":{{{pane}}},"secondary":null}}],"activeTab":0}}""", token);
            var tab = Assert.Single((await new JsonWorkspaceSessionStore().LoadAsync(root.FullName, token))!.Tabs);
            Assert.Equal("kept", tab.Draft);
            Assert.Null(tab.EditorView);
        }
        finally { root.Delete(recursive: true); }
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
