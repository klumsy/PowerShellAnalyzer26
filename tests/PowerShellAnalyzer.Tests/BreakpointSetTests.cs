using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Infrastructure;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class BreakpointSetTests
{
    internal const string Source = "$marker = 3\n$marker + 4\n'completed'\n";
    internal const string Relative = "jobs/Dispatch.ps1";
    private static readonly BreakpointHitFilter HitRule = new(BreakpointHitMode.Exactly, 2);

    [Fact]
    public async Task CrossRootSetInstallsDisabledAndRechecksTheWholeReviewedBatch()
    {
        using var files = new Files();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(22));
        var token = timeout.Token;
        await using var source = new PowerShellSession("source");
        await using var destination = new PowerShellSession("destination");
        var destinationScript = files.WriteScript(files.TargetRoot);
        var sourceScript = files.WriteScript(files.SourceRoot);
        var managedLine = await source.RestoreWorkspaceBreakpointAsync(new("source", BreakpointKind.Line,
            sourceScript, 2, 0, true, Condition: "$marker -eq 3", HitFilter: HitRule), 2, token);
        var trace = await source.RestoreWorkspaceBreakpointAsync(new("source", BreakpointKind.Line,
            sourceScript, 2, 0, true, Tracepoint: new TracepointInfo("Completed dispatch {0}", ["$marker.Detail"])
            { UseCapturePlaceholders = true }), 2, token);
        var managedName = await source.RestoreWorkspaceBreakpointAsync(new("source", BreakpointKind.Variable, null, 0, 0,
            true, "marker", VariableBreakpointAccess.Read, "$marker -eq 3", HitFilter: HitRule), cancellationToken: token);
        var existing = await source.AddNamedBreakpointAsync(BreakpointKind.Command, "Write-Output", cancellationToken: token);
        var capture = Assert.IsAssignableFrom<BreakpointEditContext>(source.CaptureBreakpointEditContext(null));
        var exported = Assert.IsType<BreakpointSetExport>(await source.TryExportBreakpointSetAsync(files.SourceRoot,
            [new(managedLine, Source, null), new(managedName, null, null), new(existing, null, null), new(trace, Source, null)], capture, token));
        Assert.Equal(0, exported.Skipped);
        Assert.Equal(Relative, exported.Entries[0].RelativePath);
        Assert.Equal("$marker -eq 3", exported.Entries[0].Condition);
        Assert.Equal(HitRule, exported.Entries[0].HitFilter);
        var store = new JsonBreakpointSetStore();
        await store.WriteNewAsync(files.SetPath, exported.Entries, token);
        var importedFile = await store.ReadAsync(files.SetPath, token);
        Assert.Equal(exported.Entries.Take(3), importedFile.Take(3));
        Assert.Equal("Completed dispatch {0}", importedFile[3].Tracepoint?.Message);
        Assert.Equal("$marker.Detail", Assert.Single(importedFile[3].Tracepoint!.Variables));
        Assert.True(importedFile[3].Tracepoint!.UseCapturePlaceholders);
        Assert.DoesNotContain(files.Root, await File.ReadAllTextAsync(files.SetPath, token));
        var old = await destination.AddNamedBreakpointAsync(BreakpointKind.Command, "Write-Output", cancellationToken: token);
        var admission = Assert.IsAssignableFrom<BreakpointEditContext>(destination.CaptureBreakpointEditContext(null));
        var review = Assert.IsAssignableFrom<IReadOnlyList<BreakpointSetReviewRow>>(
            await destination.TryReviewBreakpointSetAsync(files.TargetRoot, importedFile, admission, token));
        Assert.Contains("already targets", Assert.Single(review, row => row.Reason is not null).Reason);
        var approved = review.Where(row => row.Reason is null).Select(row => row.Entry).ToArray();
        Assert.Equal(3, approved.Length);
        await File.WriteAllTextAsync(destinationScript, "# changed\n" + Source, token);
        Assert.Null(await destination.TryImportBreakpointSetAsync(files.TargetRoot, approved, admission, token));
        Assert.Equal(old, Assert.Single(destination.GetBreakpointSnapshot()));

        await File.WriteAllTextAsync(destinationScript, Source, token);
        var imported = Assert.IsAssignableFrom<IReadOnlyList<ImportedBreakpoint>>(
            await destination.TryImportBreakpointSetAsync(files.TargetRoot, approved, admission, token));
        Assert.Equal(3, imported.Count);
        Assert.All(imported, row => Assert.True(row.Point.IsWorkspaceOwned && !row.Point.Enabled));
        var line = Assert.Single(imported, row => row.Point.Kind == BreakpointKind.Line && row.Point.Tracepoint is null);
        var importedName = Assert.Single(imported, row => row.Point.Kind == BreakpointKind.Variable);
        Assert.Equal((VariableBreakpointAccess.Read, "$marker -eq 3", HitRule),
            (importedName.Point.Access, importedName.Point.Condition, importedName.Point.HitFilter));
        var importedTrace = Assert.Single(imported, row => row.Point.Tracepoint is not null);
        Assert.Equal((2, "Completed dispatch {0}"), (importedTrace.Point.Line, importedTrace.Point.Tracepoint!.Message));
        Assert.True(importedTrace.Point.Tracepoint!.UseCapturePlaceholders);
        Assert.Equal((destinationScript, 2, "$marker -eq 3", HitRule), (line.Point.Path, line.Point.Line, line.Point.Condition, line.Point.HitFilter));
        Assert.True(Assert.Single(destination.GetBreakpointSnapshot(), point => point.Id == old.Id).Enabled);

        var request = new ExecutionRequest($"& '{destinationScript.Replace("'", "''", StringComparison.Ordinal)}'", ExecutionKind.File)
        {
            SourcePath = destinationScript, ExpectedSavedFileText = Source
        };
        var events = await destination.ExecuteAsync(request, token);
        await foreach (var item in events.ReadAllAsync(token))
        {
            Assert.IsNotType<DebuggerStoppedEvent>(item);
            Assert.IsNotType<TracepointHitEvent>(item);
            if (item is ExecutionCompletedEvent completed)
            {
                Assert.Empty(completed.Summary.Errors);
                Assert.Contains("completed", completed.Summary.OutputObjects);
            }
        }
        Assert.Equal(0, Assert.Single(destination.GetBreakpointSnapshot(), point => point.Id == line.Point.Id).HitCount);
        Assert.Null(await destination.TryImportBreakpointSetAsync(files.TargetRoot, approved, admission, token));

        _ = await destination.GetPromptTextAsync(token);
        var nowIdle = Assert.IsAssignableFrom<BreakpointEditContext>(destination.CaptureBreakpointEditContext(null));
        Assert.True(await destination.TrySetBreakpointEnabledAsync(line.Point.Id, true, nowIdle, token));
        for (var visit = 1; visit <= 2; visit++)
        {
            var stopped = false;
            var replay = await destination.ExecuteAsync(request, token);
            await foreach (var item in replay.ReadAllAsync(token))
            {
                if (item is not DebuggerStoppedEvent stop) continue;
                stopped = true;
                Assert.Equal(line.Point.Id, Assert.Single(stop.StopInfo.Breakpoints).Id);
                Assert.Equal(2, stop.StopInfo.Line);
                Assert.True(await destination.TryResumeDebuggerAsync(DebugResumeActionKind.Continue, stop.StopInfo.StopId, token));
            }
            Assert.Equal(visit == 2, stopped);
        }
    }

    [Theory]
    [InlineData("../outside.ps1")]
    [InlineData("/tmp/absolute.ps1")]
    [InlineData("C:/absolute.ps1")]
    [InlineData("jobs\\script.ps1")]
    public async Task StoreRejectsNonportablePathsAndDoesNotReplaceAnExistingFile(string path)
    {
        using var files = new Files();
        var token = TestContext.Current.CancellationToken;
        var store = new JsonBreakpointSetStore();
        PortableBreakpointEntry valid = new(BreakpointKind.Line, Relative, PortableBreakpointEntry.Fingerprint(Source), 2, 0);
        await Assert.ThrowsAsync<InvalidDataException>(() => store.WriteNewAsync(files.SetPath, [valid with { RelativePath = path }], token));
        await store.WriteNewAsync(files.SetPath, [valid], token);
        await Assert.ThrowsAnyAsync<IOException>(() => store.WriteNewAsync(files.SetPath, [valid with { Line = 3 }], token));
        Assert.Equal(valid, Assert.Single(await store.ReadAsync(files.SetPath, token)));
        var json = await File.ReadAllTextAsync(files.SetPath, token);
        await File.WriteAllTextAsync(files.SetPath, json.Replace("\"version\": 1", "\"version\": 1, \"version\": 1", StringComparison.Ordinal), token);
        await Assert.ThrowsAsync<InvalidDataException>(() => store.ReadAsync(files.SetPath, token));
    }

    internal sealed class Files : IDisposable
    {
        public string Root { get; } = Directory.CreateDirectory(Path.Combine(TestPaths.FindRepoRoot(), "Agentworking",
            $"breakpoint-set-{Guid.NewGuid():N}")).FullName;
        public string SetPath => Path.Combine(Root, "breakpoints.psa-set.json");
        public string SourceRoot => Path.Combine(Root, "source");
        public string TargetRoot => Path.Combine(Root, "target");

        public string WriteScript(string root)
        {
            var script = Path.Combine(root, "jobs", "Dispatch.ps1");
            Directory.CreateDirectory(Path.GetDirectoryName(script)!);
            File.WriteAllText(script, Source);
            return script;
        }

        public void Dispose() => Directory.Delete(Root, true);
    }
}
