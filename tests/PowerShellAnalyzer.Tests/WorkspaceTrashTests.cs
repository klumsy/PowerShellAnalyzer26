using PowerShellAnalyzer.Infrastructure;

namespace PowerShellAnalyzer.Tests;

public sealed class WorkspaceTrashTests
{
    [Fact]
    public async Task RejectsTheWorkspaceRootAndDoesNotFollowLinks()
    {
        var root = Directory.CreateTempSubdirectory("psa-trash-admission-");
        var token = TestContext.Current.CancellationToken;
        try
        {
            var folder = root.CreateSubdirectory("actual");
            var path = Path.Combine(folder.FullName, "keep.ps1");
            await File.WriteAllTextAsync(path, "'untouched'", token);
            var service = new WorkspaceTrashService();
            Assert.SkipUnless(service.IsSupported, "This platform has no supported native Trash.");
            await Assert.ThrowsAsync<ArgumentException>(() => service.InspectAsync(root.FullName, [], true, token));
            await Assert.ThrowsAsync<ArgumentException>(() => service.InspectAsync(root.FullName, ["..", "keep.ps1"], false, token));

            var link = Path.Combine(root.FullName, "linked");
            try { Directory.CreateSymbolicLink(link, folder.FullName); }
            catch (Exception error) when (OperatingSystem.IsWindows() && error is IOException or UnauthorizedAccessException)
            {
                Assert.Skip("Creating test symlinks requires Windows Developer Mode or link privileges.");
            }
            await Assert.ThrowsAsync<IOException>(() => service.InspectAsync(root.FullName, ["linked", "keep.ps1"], false, token));
            await Assert.ThrowsAsync<IOException>(() => service.InspectAsync(root.FullName, ["linked"], true, token));
            Assert.Equal("'untouched'", await File.ReadAllTextAsync(path, token));
        }
        finally { root.Delete(recursive: true); }
    }

    [Fact]
    public async Task AReplacementAtTheSamePathCannotUseAnEarlierTrashTicket()
    {
        var folder = Directory.CreateTempSubdirectory("psa-trash-identity-");
        var token = TestContext.Current.CancellationToken;
        try
        {
            const string name = "Station.ps1";
            var path = Path.Combine(folder.FullName, name);
            var preserved = Path.Combine(folder.FullName, "original.ps1");
            await File.WriteAllTextAsync(path, "'old'", token);
            var service = new WorkspaceTrashService();
            Assert.SkipUnless(service.IsSupported, "This platform has no supported native Trash.");
            var ticket = await service.InspectAsync(folder.FullName, [name], false, token);
            await service.ValidateAsync(ticket, token);
            File.Move(path, preserved);
            await File.WriteAllTextAsync(path, "'new'", token);
            await Assert.ThrowsAsync<IOException>(() => service.ValidateAsync(ticket, token));
            var wasCalled = false;
            var error = Assert.Throws<IOException>(() => WorkspaceEntryMutation.RecycleTrashEntry(ticket, token, _ => wasCalled = true));
            Assert.Contains("changed", error.Message, StringComparison.OrdinalIgnoreCase);
            Assert.False(wasCalled);
            Assert.Equal("'new'", await File.ReadAllTextAsync(path, token));
            Assert.Equal("'old'", await File.ReadAllTextAsync(preserved, token));
        }
        finally { folder.Delete(recursive: true); }
    }

    [Fact]
    public async Task MacNativeTrashReportsARecoverableLocationForAnActualFolder()
    {
        Assert.SkipUnless(OperatingSystem.IsMacOS() && Environment.GetEnvironmentVariable("PSA_TEST_NATIVE_TRASH") == "1",
            "Enable PSA_TEST_NATIVE_TRASH on macOS to exercise system Trash with a disposable folder.");
        var folder = Directory.CreateTempSubdirectory("psa-trash-native-");
        var token = TestContext.Current.CancellationToken;
        string? recycled = null;
        try
        {
            var original = folder.CreateSubdirectory($"PSA trash probe {Guid.NewGuid():N}");
            await File.WriteAllTextAsync(Path.Combine(original.FullName, "witness.ps1"), "'recoverable'", token);
            var ticket = await new WorkspaceTrashService().InspectAsync(folder.FullName, [original.Name], true, token);
            await Task.Run(() => WorkspaceEntryMutation.RecycleTrashEntry(ticket, token,
                path => recycled = NativeWorkspaceTrash.RecycleMac(path)), token);
            Assert.False(Directory.Exists(original.FullName));
            Assert.NotNull(recycled);
            Assert.True(Path.IsPathFullyQualified(recycled));
            Directory.Move(recycled, original.FullName);
            recycled = null;
            Assert.Equal("'recoverable'", await File.ReadAllTextAsync(Path.Combine(original.FullName, "witness.ps1"), token));
        }
        finally
        {
            if (recycled is not null && Directory.Exists(recycled))
                Directory.Move(recycled, Path.Combine(folder.FullName, "recovered"));
            folder.Delete(recursive: true);
        }
    }
}
