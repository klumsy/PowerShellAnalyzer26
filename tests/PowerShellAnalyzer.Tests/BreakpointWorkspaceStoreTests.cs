using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Infrastructure;

namespace PowerShellAnalyzer.Tests;

public sealed class BreakpointWorkspaceStoreTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"psa-breakpoint-store-{Guid.NewGuid():N}");
    private readonly JsonBreakpointWorkspaceStore _store = new();
    private CancellationToken Cancellation => TestContext.Current.CancellationToken;
    private string ArtifactRoot => Path.Combine(_root, "user-artifacts");
    private string JsonPath => Path.Combine(ArtifactRoot, "Debugger", "breakpoints.json");
    private string SourcePath => Path.Combine(_root, "workspace", "script.ps1");
    private SavedWorkspaceBreakpoint LineBreakpoint => new("Runspace 1", BreakpointKind.Line, SourcePath, 3, 0, true);

    [Fact]
    public async Task MissingFileReturnsEmptyWithoutCreatingDirectories()
    {
        Assert.Empty(await _store.LoadAsync(ArtifactRoot, Cancellation));
        Assert.False(Directory.Exists(_root));
    }

    [Fact]
    public async Task RegisteredStoreRoundTripsSupportedBreakpointMetadataWithoutWritingWorkspaceFiles()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(SourcePath)!);
        const string sourceText = "original source text not stored in the breakpoint file";
        await File.WriteAllTextAsync(SourcePath, sourceText, Cancellation);
        await using var provider = new ServiceCollection()
            .AddPowerShellAnalyzerInfrastructure(_root)
            .BuildServiceProvider();
        var store = provider.GetRequiredService<IBreakpointWorkspaceStore>();
        Assert.Same(store, provider.GetRequiredService<IBreakpointWorkspaceStore>());
        var anchor = new SavedBreakpointAnchor(new string('A', 64), null, new string('b', 64), new string('C', 64));
        var tracepoint = new TracepointInfo("capture {0}", ["$_", "$item.Samples[0]"]) { UseCapturePlaceholders = true };
        SavedWorkspaceBreakpoint[] entries =
        [
            LineBreakpoint with { Condition = "$item -eq 3", Anchor = anchor, HitFilter = new(BreakpointHitMode.Multiple, 3) },
            LineBreakpoint with { Line = 5, Column = 2, Enabled = false, Tracepoint = tracepoint },
            new("Runspace 1", BreakpointKind.Command, null, 0, 0, true, "Get-*", Condition: "$item -eq 3"),
            new("Runspace 2", BreakpointKind.Variable, SourcePath, 0, 0, false, "item", VariableBreakpointAccess.ReadWrite,
                HitFilter: new(BreakpointHitMode.Multiple, 4))
        ];

        await store.SaveAsync(ArtifactRoot, entries, Cancellation);
        var loaded = await new JsonBreakpointWorkspaceStore().LoadAsync(ArtifactRoot, Cancellation);

        Assert.Equal(entries.Length, loaded.Count);
        Assert.Equal(entries[0], loaded[0]);
        Assert.Equal(entries[1] with { Tracepoint = null }, loaded[1] with { Tracepoint = null });
        Assert.Equal(tracepoint.Message, loaded[1].Tracepoint!.Message);
        Assert.Equal(tracepoint.Variables, loaded[1].Tracepoint!.Variables);
        Assert.True(loaded[1].Tracepoint!.UseCapturePlaceholders);
        Assert.Equal(entries[2], loaded[2]);
        Assert.Equal(entries[3], loaded[3]);

        var json = await File.ReadAllTextAsync(JsonPath, Cancellation);
        using var document = JsonDocument.Parse(json);
        Assert.Equal(1, document.RootElement.GetProperty("schemaVersion").GetInt32());
        Assert.DoesNotContain(sourceText, json);
        Assert.DoesNotContain("\"action\"", json, StringComparison.OrdinalIgnoreCase);
        var definitions = document.RootElement.GetProperty("breakpoints");
        var filter = definitions[0].GetProperty("hitFilter");
        Assert.Equal("multiple", filter.GetProperty("mode").GetString());
        Assert.Equal(3, filter.GetProperty("count").GetInt32());
        Assert.False(filter.TryGetProperty("isValid", out _));
        Assert.False(definitions[1].TryGetProperty("hitFilter", out _));
        Assert.Equal([SourcePath], Directory.GetFiles(Path.GetDirectoryName(SourcePath)!));
        Assert.Equal(sourceText, await File.ReadAllTextAsync(SourcePath, Cancellation));
        Assert.Empty(await store.LoadAsync(Path.Combine(_root, "another-user"), Cancellation));
    }

    [Fact]
    public async Task PrivateSourceVerificationUsesVersionTwoAndIsNotInferredForLegacyEntries()
    {
        var anchor = new SavedBreakpointAnchor(new string('A', 64), null, null, new string('C', 64));
        var point = LineBreakpoint with { Anchor = anchor };
        await _store.SaveAsync(ArtifactRoot, [point], Cancellation);
        var legacy = await File.ReadAllTextAsync(JsonPath, Cancellation);
        Assert.Contains("\"schemaVersion\":1", legacy);
        Assert.DoesNotContain("verifiedForPrivateLaunch", legacy);
        Assert.False(Assert.Single(await _store.LoadAsync(ArtifactRoot, Cancellation)).Anchor!.VerifiedForPrivateLaunch);

        var verified = point with { Anchor = anchor with { VerifiedForPrivateLaunch = true } };
        await _store.SaveAsync(ArtifactRoot, [verified], Cancellation);
        var current = await File.ReadAllTextAsync(JsonPath, Cancellation);
        Assert.Contains("\"schemaVersion\":2", current);
        Assert.Equal(verified, Assert.Single(await _store.LoadAsync(ArtifactRoot, Cancellation)));
        await Assert.ThrowsAsync<InvalidDataException>(() => _store.SaveAsync(ArtifactRoot,
            [verified with { Column = 4 }], Cancellation));
        await Assert.ThrowsAsync<InvalidDataException>(() => _store.SaveAsync(ArtifactRoot,
            [verified with { SourcePath = "relative.ps1" }], Cancellation));
        Assert.Equal(current, await File.ReadAllTextAsync(JsonPath, Cancellation));

        var falselyTaggedLegacy = current.Replace("\"schemaVersion\":2", "\"schemaVersion\":1", StringComparison.Ordinal);
        await WriteRawAsync(falselyTaggedLegacy);
        await Assert.ThrowsAsync<InvalidDataException>(() => _store.LoadAsync(ArtifactRoot, Cancellation));
    }

    [Fact]
    public async Task EmptySaveAtomicallyReplacesExistingSnapshotAndKeepsUnrelatedTemp()
    {
        await _store.SaveAsync(ArtifactRoot, [LineBreakpoint], Cancellation);
        var unrelatedTemp = Path.Combine(Path.GetDirectoryName(JsonPath)!, ".breakpoints.unrelated.tmp");
        await File.WriteAllTextAsync(unrelatedTemp, "unrelated", Cancellation);

        await _store.SaveAsync(ArtifactRoot, [], Cancellation);

        Assert.Empty(await _store.LoadAsync(ArtifactRoot, Cancellation));
        Assert.Equal("unrelated", await File.ReadAllTextAsync(unrelatedTemp, Cancellation));
        Assert.Equal(2, Directory.GetFiles(Path.GetDirectoryName(JsonPath)!).Length);
    }

    [Fact]
    public async Task ConcurrentReadersAndWritersOnlyObserveCompleteSnapshots()
    {
        await _store.SaveAsync(ArtifactRoot, [LineBreakpoint], Cancellation);
        var directory = Path.GetDirectoryName(JsonPath)!;
        var first = Enumerable.Repeat(LineBreakpoint with { RunspaceName = "first" }, 60).ToArray();
        var second = Enumerable.Repeat(LineBreakpoint with { RunspaceName = "second" }, 80).ToArray();

        await Task.WhenAll(
            WriteRepeatedly(first), WriteRepeatedly(second), ReadRepeatedly(), ReadRepeatedly());

        Assert.Equal([JsonPath], Directory.GetFiles(directory));

        async Task WriteRepeatedly(IReadOnlyList<SavedWorkspaceBreakpoint> entries)
        {
            var store = new JsonBreakpointWorkspaceStore();
            for (var index = 0; index < 10; index++)
            {
                await store.SaveAsync(ArtifactRoot, entries, Cancellation);
            }
        }

        async Task ReadRepeatedly()
        {
            for (var index = 0; index < 30; index++)
            {
                var loaded = await _store.LoadAsync(ArtifactRoot, Cancellation);
                Assert.Contains(loaded.Count, new[] { 1, first.Length, second.Length });
                var name = loaded.Count == 1 ? LineBreakpoint.RunspaceName
                    : loaded.Count == first.Length ? first[0].RunspaceName : second[0].RunspaceName;
                Assert.All(loaded, entry => Assert.Equal(name, entry.RunspaceName));
            }
        }
    }

    [Fact]
    public async Task UnixSnapshotAndDebuggerDirectoryArePrivate()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        await _store.SaveAsync(ArtifactRoot, [LineBreakpoint], Cancellation);
        var privateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        Assert.Equal(privateMode, File.GetUnixFileMode(JsonPath));
        Assert.Equal(privateMode | UnixFileMode.UserExecute, File.GetUnixFileMode(Path.GetDirectoryName(JsonPath)!));
    }

    [Theory]
    [InlineData("{")]
    [InlineData("null")]
    [InlineData("{\"breakpoints\":[]}")]
    [InlineData("{\"schemaVersion\":\"1\",\"breakpoints\":[]}")]
    [InlineData("{\"schemaVersion\":1,\"breakpoints\":null}")]
    [InlineData("{\"schemaVersion\":1,\"breakpoints\":[],\"unexpected\":true}")]
    [InlineData("{\"schemaVersion\":1,\"schemaVersion\":2,\"breakpoints\":[]}")]
    [InlineData("{\"schemaVersion\":1,\"breakpoints\":[null]}")]
    [InlineData("{\"schemaVersion\":1,\"breakpoints\":[{}]}")]
    [InlineData("{\"schemaVersion\":1,\"breakpoints\":[[[[[[[[[]]]]]]]]]}")]
    public async Task InvalidJsonSurfacesManagedErrorAndIsNotOverwritten(string json)
    {
        await WriteRawAsync(json);

        await Assert.ThrowsAsync<InvalidDataException>(() => _store.LoadAsync(ArtifactRoot, Cancellation));
        await Assert.ThrowsAsync<InvalidDataException>(() => _store.SaveAsync(ArtifactRoot, [], Cancellation));
        Assert.Equal(json, await File.ReadAllTextAsync(JsonPath, Cancellation));
        Assert.Equal([JsonPath], Directory.GetFiles(Path.GetDirectoryName(JsonPath)!));
    }

    [Fact]
    public async Task SaveWithoutPriorLoadRejectsUnsupportedSchemaAndOnlyCleansItsOwnTemp()
    {
        const string json = "{\"schemaVersion\":23,\"aFutureField\":true}";
        await WriteRawAsync(json);
        var unrelatedTemp = Path.Combine(Path.GetDirectoryName(JsonPath)!, ".breakpoints.unrelated.tmp");
        await File.WriteAllTextAsync(unrelatedTemp, "unrelated", Cancellation);

        var saveError = await Assert.ThrowsAsync<InvalidDataException>(() => _store.SaveAsync(ArtifactRoot, [], Cancellation));
        var loadError = await Assert.ThrowsAsync<InvalidDataException>(() => _store.LoadAsync(ArtifactRoot, Cancellation));
        Assert.Contains("version 23", saveError.Message);
        Assert.Equal(saveError.Message, loadError.Message);
        Assert.Equal(json, await File.ReadAllTextAsync(JsonPath, Cancellation));
        Assert.Equal("unrelated", await File.ReadAllTextAsync(unrelatedTemp, Cancellation));
        Assert.Equal(2, Directory.GetFiles(Path.GetDirectoryName(JsonPath)!).Length);
    }

    [Theory]
    [InlineData("\"kind\":\"line\"", "\"kind\":90")]
    [InlineData("\"kind\":\"line\"", "\"kind\":\"arbitrary\"")]
    [InlineData("\"enabled\":true", "\"enabled\":true,\"enabled\":false")]
    [InlineData("\"enabled\":true", "\"action\":\"private payload\"")]
    [InlineData("\"enabled\":true", "\"enabled\":true,\"sourceText\":\"private payload\"")]
    [InlineData("\"line\":3", "\"line\":0")]
    [InlineData("\"line\":3", "\"line\":3,\"hitFilter\":{\"mode\":\"exactly\",\"count\":0}")]
    [InlineData("\"line\":3", "\"line\":3,\"hitFilter\":{\"mode\":0,\"count\":1}")]
    [InlineData("\"line\":3", "\"line\":3,\"hitFilter\":{\"count\":1}")]
    [InlineData("Runspace 1", "\\uD800")]
    [InlineData("Runspace 1", "\\u0000")]
    public async Task RejectsUnknownOrInvalidBreakpointFieldsWithoutEchoingPayload(string original, string replacement)
    {
        await _store.SaveAsync(ArtifactRoot, [LineBreakpoint], Cancellation);
        var json = await File.ReadAllTextAsync(JsonPath, Cancellation);
        Assert.Contains(original, json);
        await WriteRawAsync(json.Replace(original, replacement, StringComparison.Ordinal));

        var error = await Assert.ThrowsAsync<InvalidDataException>(() => _store.LoadAsync(ArtifactRoot, Cancellation));
        Assert.DoesNotContain("private payload", error.ToString());
    }

    [Fact]
    public async Task RejectsMalformedUtf8WithoutReplacingTheFile()
    {
        await _store.SaveAsync(ArtifactRoot, [LineBreakpoint], Cancellation);
        var bytes = await File.ReadAllBytesAsync(JsonPath, Cancellation);
        var index = Array.IndexOf(bytes, (byte)'R');
        Assert.InRange(index, 0, bytes.Length - 1);
        bytes[index] = 0xff;
        await File.WriteAllBytesAsync(JsonPath, bytes, Cancellation);

        await Assert.ThrowsAsync<InvalidDataException>(() => _store.LoadAsync(ArtifactRoot, Cancellation));
        await Assert.ThrowsAsync<InvalidDataException>(() => _store.SaveAsync(ArtifactRoot, [], Cancellation));
        Assert.Equal(bytes, await File.ReadAllBytesAsync(JsonPath, Cancellation));
    }

    [Fact]
    public async Task RejectsInvalidMetadataBeforeReplacingValidSnapshot()
    {
        await _store.SaveAsync(ArtifactRoot, [LineBreakpoint], Cancellation);
        SavedWorkspaceBreakpoint[] invalid =
        [
            LineBreakpoint with { RunspaceName = " " },
            LineBreakpoint with { SourcePath = null },
            LineBreakpoint with { Column = -1 },
            LineBreakpoint with { Condition = new string('x', 8193) },
            LineBreakpoint with { Condition = "$true", Tracepoint = new("", []) },
            LineBreakpoint with { HitFilter = new(BreakpointHitMode.Exactly, 0) },
            LineBreakpoint with { HitFilter = new((BreakpointHitMode)90, 3) },
            LineBreakpoint with { HitFilter = new(BreakpointHitMode.AtLeast, 3), Tracepoint = new("", []) },
            LineBreakpoint with { Tracepoint = new("", Enumerable.Repeat("item", 17).ToArray()) },
            LineBreakpoint with { Tracepoint = new("", [null!]) },
            LineBreakpoint with { Anchor = new("plain source text", null, null, new string('a', 64)) },
            new("Elsewhere", BreakpointKind.Command, null, 1, 0, true, "Get-Item"),
            new("Elsewhere", BreakpointKind.Command, null, 0, 0, true, "Get-Item", VariableBreakpointAccess.Read),
            new("Elsewhere", BreakpointKind.Command, null, 0, 0, true, "Get-Item", HitFilter: new(BreakpointHitMode.Exactly, 0)),
            new("Elsewhere", BreakpointKind.Variable, null, 0, 0, true, "item", (VariableBreakpointAccess)23)
        ];

        foreach (var breakpoint in invalid)
        {
            await Assert.ThrowsAsync<InvalidDataException>(() => _store.SaveAsync(ArtifactRoot, [breakpoint], Cancellation));
        }

        Assert.Equal([LineBreakpoint], await _store.LoadAsync(ArtifactRoot, Cancellation));
        Assert.Equal([JsonPath], Directory.GetFiles(Path.GetDirectoryName(JsonPath)!));
    }

    [Fact]
    public async Task RejectsOversizedByteAndEntryCountsInBothDirections()
    {
        var countError = await Assert.ThrowsAsync<InvalidDataException>(() =>
            _store.SaveAsync(ArtifactRoot, Enumerable.Repeat(LineBreakpoint, 2049).ToArray(), Cancellation));
        Assert.Contains("2048", countError.Message);

        var byteError = await Assert.ThrowsAsync<InvalidDataException>(() =>
            _store.SaveAsync(ArtifactRoot,
                Enumerable.Repeat(LineBreakpoint with { Condition = new string('x', 8192) }, 130).ToArray(), Cancellation));
        Assert.Contains("byte limit", byteError.Message);
        Assert.False(Directory.Exists(_root));

        await WriteRawAsync("{\"schemaVersion\":1,\"breakpoints\":[" + string.Join(',', Enumerable.Repeat("null", 2049)) + "]}");
        Assert.Equal(countError.Message,
            (await Assert.ThrowsAsync<InvalidDataException>(() => _store.LoadAsync(ArtifactRoot, Cancellation))).Message);

        await WriteRawAsync(new string(' ', (1024 * 1024) + 1));
        Assert.Equal(byteError.Message,
            (await Assert.ThrowsAsync<InvalidDataException>(() => _store.LoadAsync(ArtifactRoot, Cancellation))).Message);
    }

    [Fact]
    public async Task CancellationDoesNotModifyExistingSnapshot()
    {
        await _store.SaveAsync(ArtifactRoot, [LineBreakpoint], Cancellation);
        var cancelled = new CancellationToken(canceled: true);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _store.LoadAsync(ArtifactRoot, cancelled));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _store.SaveAsync(ArtifactRoot, [], cancelled));

        Assert.Equal([LineBreakpoint], await _store.LoadAsync(ArtifactRoot, Cancellation));
        Assert.Equal([JsonPath], Directory.GetFiles(Path.GetDirectoryName(JsonPath)!));
    }

    private async Task WriteRawAsync(string json)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(JsonPath)!);
        await File.WriteAllTextAsync(JsonPath, json, Cancellation);
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }
}
