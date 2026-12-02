using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Infrastructure;

namespace PowerShellAnalyzer.Tests;

public sealed class ScriptLaunchProfileStoreTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task RoundTripsTypedSettingsAndSeparatesFilesWithTheSameName()
    {
        using var fixture = new Fixture();
        var store = new JsonScriptLaunchProfileStore();
        Assert.Empty((await store.LoadAsync(fixture.Root, fixture.ScriptPath, Token)).Profiles);
        var run = Create("Staging", """{"Station":"North Ridge","DryRun":true}""", """[15,["a",null,false]]""", fixture.Root);
        var check = Create("Preview");
        var written = await store.SaveAsync(fixture.Root, fixture.ScriptPath, new(Guid.Empty, [run, check]), Token);
        Assert.NotEqual(Guid.Empty, written.Revision);

        var load = await new JsonScriptLaunchProfileStore().LoadAsync(fixture.Root, fixture.ScriptPath, Token);
        Assert.Equal(written.Revision, load.Revision);
        Assert.Equal(["Preview", "Staging"], load.Profiles.Select(profile => profile.Name));
        var restored = load.Profiles[1].Options;
        Assert.Equal(run.Options.WorkingDirectory, restored.WorkingDirectory);
        Assert.Equal(run.Options.NamedArguments.GetRawText(), restored.NamedArguments.GetRawText());
        Assert.Equal(run.Options.PositionalArguments.GetRawText(), restored.PositionalArguments.GetRawText());
        Assert.Empty((await store.LoadAsync(fixture.Root, fixture.OtherScriptPath, Token)).Profiles);
        Assert.Empty((await store.LoadAsync(Path.Combine(fixture.Root, "another-user"), fixture.ScriptPath, Token)).Profiles);
        if (!OperatingSystem.IsWindows())
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(fixture.SettingsFile));
    }

    [Fact]
    public async Task RejectsStaleConflictingAndCancelledChangesWithoutOverwriting()
    {
        using var fixture = new Fixture();
        var store = new JsonScriptLaunchProfileStore();
        var first = await store.SaveAsync(fixture.Root, fixture.ScriptPath, new(Guid.Empty, [Create("Staging")]), Token);
        var newer = await store.SaveAsync(fixture.Root, fixture.ScriptPath, first with { Profiles = [Create("Updated")] }, Token);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            store.SaveAsync(fixture.Root, fixture.ScriptPath, first with { Profiles = [] }, Token));
        await Assert.ThrowsAsync<InvalidDataException>(() => store.SaveAsync(fixture.Root, fixture.ScriptPath,
            newer with { Profiles = [Create("Preview"), Create("preview")] }, Token));
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            store.SaveAsync(fixture.Root, fixture.ScriptPath, newer with { Profiles = [] }, cancelled.Token));
        var unchanged = await store.LoadAsync(fixture.Root, fixture.ScriptPath, Token);
        Assert.Equal(newer.Revision, unchanged.Revision);
        Assert.Equal("Updated", Assert.Single(unchanged.Profiles).Name);

        var removed = await store.SaveAsync(fixture.Root, fixture.ScriptPath, unchanged with { Profiles = [] }, Token);
        Assert.NotEqual(unchanged.Revision, removed.Revision);
        Assert.Empty((await store.LoadAsync(fixture.Root, fixture.ScriptPath, Token)).Profiles);
    }

    [Fact]
    public async Task RejectsTamperedTypesAndLeavesTheOriginalFileForRecovery()
    {
        using var fixture = new Fixture();
        var store = new JsonScriptLaunchProfileStore();
        var written = await store.SaveAsync(fixture.Root, fixture.ScriptPath, new(Guid.Empty, [Create("Staging")]), Token);
        var original = await File.ReadAllTextAsync(fixture.SettingsFile, Token);
        var corrupt = original.Replace("\"positional\": \"[]\"", "\"positional\": \"{}\"", StringComparison.Ordinal);
        Assert.NotEqual(original, corrupt);
        await File.WriteAllTextAsync(fixture.SettingsFile, corrupt, Token);
        await Assert.ThrowsAsync<InvalidDataException>(() => store.LoadAsync(fixture.Root, fixture.ScriptPath, Token));
        await Assert.ThrowsAsync<InvalidDataException>(() => store.SaveAsync(fixture.Root, fixture.ScriptPath, written, Token));
        Assert.Equal(corrupt, await File.ReadAllTextAsync(fixture.SettingsFile, Token));
    }

    private static ScriptLaunchProfile Create(string name, string named = "{}", string positional = "[]", string? directory = null)
    {
        Assert.True(ScriptLaunchOptions.TryParse(directory, named, positional, out var options, out var error), error);
        return new(name, options!);
    }

    private sealed class Fixture : IDisposable
    {
        private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("psa-launch-profiles-store-");
        public string Root => _directory.FullName;
        public string ScriptPath => Path.Combine(Root, "Survey.ps1");
        public string OtherScriptPath => Path.Combine(Root, "another-workspace", "Survey.ps1");
        public string SettingsFile => Assert.Single(Directory.GetFiles(Path.Combine(Root, "ScriptLaunchProfiles"), "*.json"));
        public void Dispose() => _directory.Delete(recursive: true);
    }
}
