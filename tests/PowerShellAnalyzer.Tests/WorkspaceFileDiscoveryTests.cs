using PowerShellAnalyzer.Infrastructure;

namespace PowerShellAnalyzer.Tests;

public sealed class WorkspaceFileDiscoveryTests
{
    [Fact]
    public async Task ScanAndOpenChecksStayInsideWorkspaceAndSkipLinks()
    {
        using var fixture = new TemporaryDirectory();
        var workspace = fixture.Root.CreateSubdirectory("workspace");
        var sibling = fixture.Root.CreateSubdirectory("workspace-other");
        var first = AddFile(workspace, "hello.ps1");
        var nested = AddFile(workspace.CreateSubdirectory("scripts/deep"), "build.ps1");
        AddFile(workspace.CreateSubdirectory(".git"), "config");
        var outside = AddFile(sibling, "secret.ps1");
        var linkedFolder = Path.Combine(workspace.FullName, "linked");
        var linkedFile = Path.Combine(workspace.FullName, "linked.ps1");
        var linkedRoot = Path.Combine(fixture.Root.FullName, "linked-root");
        if (!OperatingSystem.IsWindows())
        {
            Directory.CreateSymbolicLink(linkedFolder, sibling.FullName);
            File.CreateSymbolicLink(linkedFile, outside);
            Directory.CreateSymbolicLink(linkedRoot, workspace.FullName);
        }

        var service = new WorkspaceFileDiscovery();
        var token = TestContext.Current.CancellationToken;
        var result = await service.ScanAsync(workspace.FullName, token);
        Assert.False(result.LimitReached);
        Assert.Equal(0, result.UnreadableFolders);
        Assert.Equal(new[] { "hello.ps1", "scripts/deep/build.ps1" }, result.Files.Select(file => file.RelativePath));
        Assert.True(await service.CanOpenAsync(workspace.FullName, first, token));
        Assert.True(await service.CanOpenAsync(workspace.FullName, nested, token));
        Assert.False(await service.CanOpenAsync(workspace.FullName, outside, token));
        Assert.False(await service.CanOpenAsync(workspace.FullName, Path.GetDirectoryName(nested)!, token));
        File.Delete(first);
        Assert.False(await service.CanOpenAsync(workspace.FullName, first, token));

        if (!OperatingSystem.IsWindows())
        {
            Assert.False(await service.CanOpenAsync(workspace.FullName, linkedFile, token));
            Assert.False(await service.CanOpenAsync(workspace.FullName, Path.Combine(linkedFolder, "secret.ps1"), token));
            await Assert.ThrowsAsync<IOException>(() => service.ScanAsync(linkedRoot, token));
            File.CreateSymbolicLink(first, outside);
            Assert.False(await service.CanOpenAsync(workspace.FullName, first, token));
        }
    }

    [Fact]
    public async Task ScanReportsFolderBudgetAndHonorsCancellation()
    {
        using var fixture = new TemporaryDirectory();
        AddFile(fixture.Root, "near-root.ps1");
        for (var index = 0; index < 520; index++)
        {
            AddFile(fixture.Root.CreateSubdirectory($"folder-{index:000}"), "nested.ps1");
        }

        var service = new WorkspaceFileDiscovery();
        var result = await service.ScanAsync(fixture.Root.FullName, TestContext.Current.CancellationToken);
        Assert.True(result.LimitReached);
        Assert.Equal(512, result.Files.Count);
        Assert.Contains(result.Files, file => file.RelativePath == "near-root.ps1");
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.ScanAsync(fixture.Root.FullName, cancelled.Token));
    }

    private static string AddFile(DirectoryInfo folder, string name)
    {
        var path = Path.Combine(folder.FullName, name);
        File.WriteAllText(path, "# fixture");
        return path;
    }

    private sealed class TemporaryDirectory : IDisposable
    {
        public DirectoryInfo Root { get; } = Directory.CreateTempSubdirectory("psa-quick-open-scan-");
        public void Dispose() => Root.Delete(recursive: true);
    }
}
