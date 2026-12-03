using Avalonia.Headless.XUnit;
using Microsoft.Extensions.DependencyInjection;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Infrastructure;

namespace PowerShellAnalyzer.Tests;

public sealed class FileSnippetCatalogTests
{
    [Fact]
    public async Task LoadsRepoSnippetFiles()
    {
        var repoRoot = TestPaths.FindRepoRoot();
        var catalog = new FileSnippetCatalog(Path.Combine(repoRoot, "snippets"));

        var snippets = await catalog.GetSnippetsAsync();

        Assert.NotEmpty(snippets);
        Assert.Contains(snippets, snippet => snippet.Name == "GetProcessGrid");
        Assert.Contains(snippets, snippet => snippet.Name == "XmlSample");
        Assert.All(snippets, snippet => Assert.False(string.IsNullOrWhiteSpace(snippet.ScriptText)));
    }

    [AvaloniaFact]
    public async Task AppleDoubleAndCorruptSnippetsDoNotStopWorkbenchStartup()
    {
        var folder = Directory.CreateTempSubdirectory("psa-snippet-startup-");
        var token = TestContext.Current.CancellationToken;
        try
        {
            var fixture = Path.Combine(TestPaths.FindRepoRoot(), "snippets", "function-reading.json");
            File.Copy(fixture, Path.Combine(folder.FullName, "function-reading.json"));
            // Apple's metadata signature starts with a NUL byte; it is not a JSON snippet.
            await File.WriteAllBytesAsync(Path.Combine(folder.FullName, "._function-reading.json"),
                new byte[] { 0x00, 0x05, 0x16, 0x07 }, token);
            await File.WriteAllTextAsync(Path.Combine(folder.FullName, "truncated.json"), "{\"Name\":", token);
            await File.WriteAllTextAsync(Path.Combine(folder.FullName, "missing-script.json"), "{\"Name\":\"Incomplete\"}", token);
            var catalog = new FileSnippetCatalog(folder.FullName);
            await using var shell = await UiTestHost.LaunchMainWindowAsync(
                configureServices: services => services.AddSingleton<ISnippetCatalog>(catalog));
            var snippet = Assert.Single(shell.ViewModel.Snippets);
            Assert.Equal(Assert.Single(await new FileSnippetCatalog(Path.Combine(TestPaths.FindRepoRoot(), "snippets"))
                .GetSnippetsAsync(token), value => value.Name == snippet.Name).ScriptText, snippet.ScriptText);
            Assert.Empty(shell.Window.OwnedWindows.OfType<StartupFailureWindow>());
            var runspace = shell.ViewModel.SelectedRunspace!;
            runspace.CommandText = "6 * 7";
            await shell.ViewModel.RunCommandCommand.ExecuteAsync(null);
            await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.ResultRows.Contains(42));
        }
        finally { folder.Delete(recursive: true); }
    }
}
