using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Infrastructure;

namespace PowerShellAnalyzer.Tests;

public sealed class EditorAppearanceStoreTests : IDisposable
{
    private readonly DirectoryInfo _profile = Directory.CreateTempSubdirectory("psa-editor-appearance-");
    private readonly JsonEditorAppearanceStore _store = new();
    private string FilePath => Path.Combine(_profile.FullName, "Editor", "appearance.json");

    [Fact]
    public async Task SavesOnlyAppearanceAndAtomicallyReplacesIt()
    {
        Assert.Equal(EditorAppearance.Default, await _store.LoadAsync(_profile.FullName));
        await new JsonEditorAliasPreferenceStore().SaveAsync(_profile.FullName, true);
        var edited = new EditorAppearance(22, true, false,
            EditorAppearance.Default.SyntaxColors.Add(EditorSyntaxElement.Command, "#FFE088")) { ShowStickyScopes = false };
        await _store.SaveAsync(_profile.FullName, edited);
        var loaded = await new JsonEditorAppearanceStore().LoadAsync(_profile.FullName);
        Assert.Equal(22, loaded.FontSize);
        Assert.True(loaded.WordWrap);
        Assert.False(loaded.ShowLineNumbers);
        Assert.False(loaded.ShowStickyScopes);
        Assert.Equal("#FFE088", loaded.SyntaxColors[EditorSyntaxElement.Command]);

        using var canceled = new CancellationTokenSource();
        await canceled.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _store.SaveAsync(
            _profile.FullName, EditorAppearance.Default, canceled.Token));
        Assert.Equal(22, (await _store.LoadAsync(_profile.FullName)).FontSize);
        await _store.SaveAsync(_profile.FullName, EditorAppearance.Default);
        Assert.Empty((await _store.LoadAsync(_profile.FullName)).SyntaxColors);
        Assert.True(await new JsonEditorAliasPreferenceStore().LoadAsync(_profile.FullName));
        Assert.Empty(Directory.EnumerateFiles(Path.GetDirectoryName(FilePath)!, "*.tmp"));
        if (!OperatingSystem.IsWindows())
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(FilePath));
    }

    [Fact]
    public async Task ExistingSettingsDefaultToShowingStickyScopes()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        await File.WriteAllTextAsync(FilePath, """{"FontSize":17,"WordWrap":true,"ShowLineNumbers":false,"SyntaxColors":{}}""");
        var settings = await _store.LoadAsync(_profile.FullName);
        Assert.Equal(17, settings.FontSize);
        Assert.True(settings.ShowStickyScopes);
    }

    [Theory]
    [InlineData("not JSON")]
    [InlineData("{\"FontSize\":75,\"SyntaxColors\":{}}")]
    [InlineData("{\"FontSize\":13,\"SyntaxColors\":{\"Command\":\"red\"}}")]
    [InlineData("{\"FontSize\":13,\"SyntaxColors\":{\"999\":\"#FFFFFF\"}}")]
    [InlineData("{\"FontSize\":13,\"SyntaxColors\":null}")]
    public async Task InvalidProfileFallsBackWithoutRewritingIt(string contents)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        await File.WriteAllTextAsync(FilePath, contents);
        Assert.Equal(EditorAppearance.Default, await _store.LoadAsync(_profile.FullName));
        Assert.Equal(contents, await File.ReadAllTextAsync(FilePath));
    }

    [Fact]
    public async Task OversizedProfileIsNotParsed()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        await File.WriteAllTextAsync(FilePath, "{\"FontSize\":19,\"SyntaxColors\":{}}" + new string(' ', 4096));
        Assert.Equal(EditorAppearance.Default, await _store.LoadAsync(_profile.FullName));
    }

    public void Dispose() => _profile.Delete(recursive: true);
}
