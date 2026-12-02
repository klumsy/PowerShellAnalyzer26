using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Infrastructure;

namespace PowerShellAnalyzer.Tests;

public sealed class UserSnippetStoreTests
{
    [Fact]
    public async Task PersistsExactSourceAndFieldsAndRejectsAnOlderRevision()
    {
        using var root = new TestDirectory();
        var ct = TestContext.Current.CancellationToken;
        var firstWriter = new JsonUserSnippetStore();
        var secondWriter = new JsonUserSnippetStore();
        Assert.Equal(UserSnippetSnapshot.Empty, await firstWriter.ReadAsync(root.Path, ct));
        var first = new UserSnippet(Guid.NewGuid(), new("Runbook", "Build report", "'North dock'\r\n'North dock'\n", ["North dock"]));
        var saved = await firstWriter.WriteAsync(root.Path, Guid.Empty, [first], ct);
        var loaded = await secondWriter.ReadAsync(root.Path, ct);
        var entry = Assert.Single(loaded.Entries);
        Assert.Equal(saved.Revision, loaded.Revision);
        Assert.Equal(first.Id, entry.Id);
        Assert.Equal(first.Definition.ScriptText, entry.Definition.ScriptText);
        Assert.Equal(first.Definition.EditableFields, entry.Definition.EditableFields);
        await Assert.ThrowsAsync<InvalidOperationException>(() => secondWriter.WriteAsync(root.Path, Guid.Empty, [], ct));
        Assert.Equal(saved.Revision, (await firstWriter.ReadAsync(root.Path, ct)).Revision);

        var updated = await secondWriter.WriteAsync(root.Path, saved.Revision, [], ct);
        Assert.NotEqual(saved.Revision, updated.Revision);
        Assert.Empty((await firstWriter.ReadAsync(root.Path, ct)).Entries);
        Assert.Empty(Directory.GetFiles(System.IO.Path.Combine(root.Path, "Editor"), "*.tmp"));
    }

    [Fact]
    public async Task ACorruptLibraryCannotBeOverwritten()
    {
        using var root = new TestDirectory();
        var ct = TestContext.Current.CancellationToken;
        var dir = Directory.CreateDirectory(System.IO.Path.Combine(root.Path, "Editor"));
        var path = System.IO.Path.Combine(dir.FullName, "user-snippets.json");
        const string invalid = "{\"version\":9}";
        await File.WriteAllTextAsync(path, invalid, ct);
        var store = new JsonUserSnippetStore();
        await Assert.ThrowsAsync<InvalidDataException>(() => store.ReadAsync(root.Path, ct));
        await Assert.ThrowsAsync<InvalidDataException>(() => store.WriteAsync(root.Path, Guid.Empty, [], ct));
        Assert.Equal(invalid, await File.ReadAllTextAsync(path, ct));
    }

    [Fact]
    public async Task DuplicateNamesAndUnresolvableFieldsAreRejectedBeforePublication()
    {
        using var root = new TestDirectory();
        var ct = TestContext.Current.CancellationToken;
        var store = new JsonUserSnippetStore();
        var entry = new UserSnippet(Guid.NewGuid(), new("Report", "", "$name", ["name"]));
        await Assert.ThrowsAsync<InvalidDataException>(() => store.WriteAsync(root.Path, Guid.Empty, [entry,
            new(Guid.NewGuid(), entry.Definition with { Name = "report" })], ct));
        await Assert.ThrowsAsync<InvalidDataException>(() => store.WriteAsync(root.Path, Guid.Empty,
            [entry with { Definition = entry.Definition with { EditableFields = ["unmatched"] } }], ct));
        Assert.Equal(UserSnippetSnapshot.Empty, await store.ReadAsync(root.Path, ct));
    }

    [Fact]
    public async Task ConcurrentWritesFromOneRevisionCannotBothPublish()
    {
        using var root = new TestDirectory();
        var ct = TestContext.Current.CancellationToken;
        var outcomes = await Task.WhenAll(AttemptAsync("First"), AttemptAsync("Second"));
        Assert.Equal(1, outcomes.Count(success => success));
        Assert.Single((await new JsonUserSnippetStore().ReadAsync(root.Path, ct)).Entries);

        async Task<bool> AttemptAsync(string name)
        {
            try
            {
                await new JsonUserSnippetStore().WriteAsync(root.Path, Guid.Empty, [new(Guid.NewGuid(), new(name, "", "42"))], ct);
                return true;
            }
            catch (Exception error) when (error is IOException or InvalidOperationException) { return false; }
        }
    }

    private sealed class TestDirectory : IDisposable
    {
        public string Path { get; } = Directory.CreateTempSubdirectory("psa-user-snippets-").FullName;
        public void Dispose() => Directory.Delete(Path, recursive: true);
    }
}
