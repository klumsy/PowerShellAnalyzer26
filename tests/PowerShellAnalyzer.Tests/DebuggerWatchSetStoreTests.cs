using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Infrastructure;

namespace PowerShellAnalyzer.Tests;

public sealed class DebuggerWatchSetStoreTests
{
    [Fact]
    public async Task RoundTripsExactExpressionsWithoutOverwritingAnExistingFile()
    {
        var token = TestContext.Current.CancellationToken;
        var root = Directory.CreateTempSubdirectory("psa-watch-set-store-");
        try
        {
            var store = new JsonDebuggerWatchSetStore();
            var path = Path.Combine(root.FullName, "route-watch.json");
            DebuggerWatchSetEntry[] values = [new("$route['West']", true), new("$route['west']", false), new("$(\r\n    41 + 1\r\n)", true)];
            await store.WriteNewAsync(path, values, token);
            Assert.Equal(values, await store.ReadAsync(path, token));
            if (!OperatingSystem.IsWindows())
                Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(path));
            var bytes = await File.ReadAllBytesAsync(path, token);
            await Assert.ThrowsAnyAsync<IOException>(() => store.WriteNewAsync(path, [new("$different", false)], token));
            Assert.Equal(bytes, await File.ReadAllBytesAsync(path, token));
            Assert.Single(Directory.EnumerateFiles(root.FullName));
        }
        finally { root.Delete(recursive: true); }
    }

    [Theory]
    [InlineData("""{"version":2,"entries":[{"expression":"$count","pinned":false}]}""")]
    [InlineData("""{"version":1,"entries":[{"expression":"$count","pinned":false},{"expression":"$count","pinned":true}]}""")]
    [InlineData("""{"version":1,"entries":[{"expression":"$count","pinned":false,"enabled":true}]}""")]
    [InlineData("""{"version":1,"entries":[{"expression":"  ","pinned":false}]}""")]
    public async Task DoesNotTrustMalformedOrUnexpectedFields(string json)
    {
        var token = TestContext.Current.CancellationToken;
        var root = Directory.CreateTempSubdirectory("psa-watch-set-invalid-");
        try
        {
            var path = Path.Combine(root.FullName, "watch.json");
            await File.WriteAllTextAsync(path, json, token);
            var store = new JsonDebuggerWatchSetStore();
            var error = await Record.ExceptionAsync(() => store.ReadAsync(path, token));
            Assert.True(error is InvalidDataException or System.Text.Json.JsonException);
        }
        finally { root.Delete(recursive: true); }
    }
}
