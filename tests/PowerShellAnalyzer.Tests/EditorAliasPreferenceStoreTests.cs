using PowerShellAnalyzer.Infrastructure;

namespace PowerShellAnalyzer.Tests;

public sealed class EditorAliasPreferenceStoreTests : IDisposable
{
    private readonly DirectoryInfo _profile = Directory.CreateTempSubdirectory("psa-editor-preferences-");
    private readonly JsonEditorAliasPreferenceStore _store = new();
    private string EditorDirectory => Path.Combine(_profile.FullName, "Editor");
    private string PreferencePath => Path.Combine(EditorDirectory, "auto-expand-aliases.json");
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task MissingPreferenceDefaultsOffWithoutCreatingProfileFiles()
    {
        Assert.False(await _store.LoadAsync(_profile.FullName, Token));
        Assert.False(Directory.Exists(EditorDirectory));
    }

    [Theory]
    [InlineData("")]
    [InlineData("null")]
    [InlineData("\"true\"")]
    [InlineData("1")]
    [InlineData("{\"autoExpandAliases\":true}")]
    [InlineData("true false")]
    [InlineData("tru")]
    public async Task BadPreferenceDefaultsOffAndIsOnlyReplacedByAnExplicitSave(string contents)
    {
        Directory.CreateDirectory(EditorDirectory);
        await File.WriteAllTextAsync(PreferencePath, contents, Token);

        Assert.False(await _store.LoadAsync(_profile.FullName, Token));
        Assert.Equal(contents, await File.ReadAllTextAsync(PreferencePath, Token));
        await _store.SaveAsync(_profile.FullName, true, Token);
        Assert.True(await new JsonEditorAliasPreferenceStore().LoadAsync(_profile.FullName, Token));
    }

    [Fact]
    public async Task OversizedPreferenceDefaultsOff()
    {
        Directory.CreateDirectory(EditorDirectory);
        await File.WriteAllTextAsync(PreferencePath, "true" + new string(' ', 100), Token);
        Assert.False(await _store.LoadAsync(_profile.FullName, Token));
    }

    [Fact]
    public async Task WritesReplaceOnlyThisPreferenceAndLeaveOpenReadersAnIntactSnapshot()
    {
        var debugger = _profile.CreateSubdirectory("Debugger");
        var breakpoints = Path.Combine(debugger.FullName, "breakpoints.json");
        await File.WriteAllTextAsync(breakpoints, """{"schemaVersion":1,"breakpoints":[]}""", Token);
        var priorBreakpoints = await File.ReadAllBytesAsync(breakpoints, Token);
        await _store.SaveAsync(_profile.FullName, true, Token);
        Assert.True(await new JsonEditorAliasPreferenceStore().LoadAsync(_profile.FullName, Token));
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(PreferencePath));
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute,
                File.GetUnixFileMode(EditorDirectory));
        }

        var otherSettings = Path.Combine(EditorDirectory, "other-settings.json");
        await File.WriteAllTextAsync(otherSettings, """{"tabWidth":2}""", Token);
        if (OperatingSystem.IsWindows())
        {
            await _store.SaveAsync(_profile.FullName, false, Token);
        }
        else
        {
            using var oldReader = new StreamReader(File.Open(PreferencePath, FileMode.Open, FileAccess.Read,
                FileShare.Read | FileShare.Delete));
            await _store.SaveAsync(_profile.FullName, false, Token);
            Assert.Equal("true", await oldReader.ReadToEndAsync(Token));
        }
        Assert.Equal("false", await File.ReadAllTextAsync(PreferencePath, Token));
        Assert.False(await new JsonEditorAliasPreferenceStore().LoadAsync(_profile.FullName, Token));
        Assert.Equal(priorBreakpoints, await File.ReadAllBytesAsync(breakpoints, Token));
        Assert.Equal("""{"tabWidth":2}""", await File.ReadAllTextAsync(otherSettings, Token));
        Assert.Empty(Directory.GetFiles(EditorDirectory, "*.tmp"));
    }

    [Fact]
    public async Task FailedReplacementCleansUpItsTempFileWithoutTouchingTheDestination()
    {
        Directory.CreateDirectory(PreferencePath);
        Assert.False(await _store.LoadAsync(_profile.FullName, Token));

        var error = await Record.ExceptionAsync(() => _store.SaveAsync(_profile.FullName, true, Token));
        Assert.True(error is IOException or UnauthorizedAccessException, error?.ToString());
        Assert.True(Directory.Exists(PreferencePath));
        Assert.Empty(Directory.GetFiles(EditorDirectory, "*.tmp"));
    }

    public void Dispose() => _profile.Delete(recursive: true);
}
