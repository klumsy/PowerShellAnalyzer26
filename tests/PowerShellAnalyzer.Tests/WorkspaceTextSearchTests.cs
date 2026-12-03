using System.Text;
using System.Runtime.InteropServices;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Application.Services;
using PowerShellAnalyzer.Infrastructure;

namespace PowerShellAnalyzer.Tests;

public sealed class WorkspaceTextSearchTests
{
    [Fact]
    public async Task ExplicitExplorerReadAllowsOtherTextExtensionsWithoutFollowingLinks()
    {
        if (!HasAnchoredFolderSearch) return;
        using var files = new SearchFiles();
        using var outside = new SearchFiles();
        var token = TestContext.Current.CancellationToken;
        var config = files.Write("settings/relay.yaml", "");
        await File.WriteAllTextAsync(config, "station: Beacon\r\n", new UnicodeEncoding(false, true), token);
        var binary = files.Write("payload.bin", "");
        await File.WriteAllBytesAsync(binary, [1, 2, 3, 127], token);
        var large = files.Write("large.txt", new string('a', 512 * 1024 + 1));
        var outOfScope = outside.Write("private.txt", "not exposed");
        using var anchor = (await new WorkspaceTextSearch().CaptureFolderSearchRootAsync(files.Root, token))!;

        var text = Assert.IsType<WorkspaceDocumentText>(await anchor.ReadExplicitFileAsync(config, token));
        Assert.Equal("station: Beacon\r\n", text.Text);
        Assert.Equal(WorkspaceTextEncoding.Utf16LittleEndian, text.Encoding);
        Assert.Null(await anchor.ReadExplicitFileAsync(binary, token));
        Assert.Null(await anchor.ReadExplicitFileAsync(large, token));
        Assert.Null(await anchor.ReadExplicitFileAsync(outOfScope, token));
        Assert.Null(await anchor.ReadExplicitFileAsync(Path.GetDirectoryName(config)!, token));
        if (!OperatingSystem.IsWindows())
        {
            var linked = Path.Combine(files.Root, "linked.yaml");
            File.CreateSymbolicLink(linked, outOfScope);
            Assert.Null(await anchor.ReadExplicitFileAsync(linked, token));
            var linkedFolder = Path.Combine(files.Root, "linked-folder");
            Directory.CreateSymbolicLink(linkedFolder, outside.Root);
            Assert.Null(await anchor.ReadExplicitFileAsync(Path.Combine(linkedFolder, "private.txt"), token));
        }
    }
    [Fact]
    public async Task RegexMatchesDraftsAndExpandsEachCaptureAgainstItsOriginalLine()
    {
        using var files = new SearchFiles();
        var token = TestContext.Current.CancellationToken;
        var path = files.Write("scripts/Active.ps1", "# saved");
        files.Write("scripts/Notes.md", "relay-102");
        Assert.True(WorkspaceSearchPathFilter.TryParse("*.ps1", out var filter, out _));
        const string draft = "prefix\r\n  Relay-042 and relay-730\rnext";
        const string query = @"(relay)-(?<id>\d{3})";
        const string replacement = "S${id}:$1:$$";
        var service = new WorkspaceTextSearch();
        var result = await service.FindAsync(files.Root, query, false, [new(path, draft, true, "# saved")], token,
            filter, new(replacement));
        Assert.Null(result.Error);
        Assert.Collection(result.Matches,
            match => Assert.Equal((2, 3, "Relay-042", "S042:Relay:$"), (match.Line, match.Column, match.MatchedText, match.ExpandedReplacement)),
            match => Assert.Equal((2, 17, "relay-730", "S730:relay:$"), (match.Line, match.Column, match.MatchedText, match.ExpandedReplacement)));
        Assert.All(result.Matches, match => Assert.True(match.FromDraft));
        var composed = Assert.IsType<WorkspaceReplacement.Change>(
            WorkspaceReplacement.Compose(draft, result.Matches, replacement, token, useRegex: true));
        Assert.Equal("prefix\r\n  S042:Relay:$ and S730:relay:$\rnext", composed.Updated);
        Assert.Null(WorkspaceReplacement.Compose(draft + "\nlater", result.Matches, replacement, token, useRegex: true));

        if (HasAnchoredFolderSearch)
        {
            using var anchor = Assert.IsAssignableFrom<PowerShellAnalyzer.Application.Abstractions.IWorkspaceFolderSearchRoot>(
                await service.CaptureFolderSearchRootAsync(files.Root, token));
            var scoped = await anchor.FindAsync(Path.Combine(files.Root, "scripts"), query, true,
                [new(path, draft, true, "# saved")], token, filter, new());
            var hit = Assert.Single(scoped.Matches);
            Assert.Equal("relay-730", hit.MatchedText);
            Assert.Equal(24, hit.LocateIn(draft));
            Assert.NotNull(hit.Identity);
        }
    }

    [Fact]
    public async Task RegexZeroWidthInsertionsPreserveCrLfAndFindTrailingEmptyLine()
    {
        using var files = new SearchFiles();
        var token = TestContext.Current.CancellationToken;
        const string original = "north\r\n\rsouth\n";
        files.Write("records.txt", original);
        var service = new WorkspaceTextSearch();
        var result = await service.FindAsync(files.Root, "^", true, [], token, regex: new("> "));
        Assert.Equal(new int?[] { 0, 7, 8, 14 }, result.Matches.Select(hit => hit.LocateIn(original)));
        Assert.All(result.Matches, hit =>
        {
            Assert.Empty(hit.MatchedText);
            Assert.NotEmpty(hit.MatchPreview);
        });
        var change = Assert.IsType<WorkspaceReplacement.Change>(
            WorkspaceReplacement.Compose(original, result.Matches, "> ", token, useRegex: true));
        Assert.Equal("> north\r\n> \r> south\n> ", change.Updated);
        Assert.Null(WorkspaceReplacement.Compose(original, [result.Matches[0], result.Matches[0]], "> ", token, useRegex: true));
    }

    [Theory]
    [InlineData("(", null, "Invalid regular expression")]
    [InlineData("a|^(b+)+$", null, "timed out")]
    [InlineData("^.{1024}", "$&x", "exceeds 1,024")]
    public async Task RegexFailuresDoNotReturnPartialMatches(string pattern, string? replacement, string message)
    {
        using var files = new SearchFiles();
        var token = TestContext.Current.CancellationToken;
        files.Write("01.txt", "a");
        files.Write("02.txt", new string('b', 4096) + "!");
        var result = await new WorkspaceTextSearch().FindAsync(files.Root, pattern, true, [], token, regex: new(replacement));
        Assert.Empty(result.Matches);
        Assert.Contains(message, result.Error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task RegexReplacementCannotSplitASupplementaryCharacter()
    {
        using var files = new SearchFiles();
        var token = TestContext.Current.CancellationToken;
        files.Write("unicode.txt", "Station \U0001f4e1");
        var result = await new WorkspaceTextSearch().FindAsync(files.Root, ".", true, [], token, regex: new("x"));
        Assert.Empty(result.Matches);
        Assert.Contains("splits a Unicode character", result.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task FilePatternsExcludeSourcesBeforeResultAndReadLimitsAndFilterOpenBuffers()
    {
        var token = TestContext.Current.CancellationToken;
        using var files = new SearchFiles();
        var excluded = files.Write("scripts/archive/Old.ps1", string.Concat(Enumerable.Repeat("needle\n", 300)));
        files.Write("scripts/archive/Large.ps1", new string('x', 512 * 1024 + 1));
        var draft = files.Write("scripts/current/Live.PS1", "# saved");
        var disk = files.Write("scripts/Root.ps1", "# needle");
        files.Write("scripts/notes.md", "# needle");
        files.Write("other/match.ps1", "# needle");
        var service = new WorkspaceTextSearch();
        Assert.True(WorkspaceSearchPathFilter.TryParse("scripts/**/*.ps1; !scripts/archive/**", out var workspaceFilter, out _));
        var open = new[] { new WorkspaceTextBuffer(draft, "# draft needle", true, "# saved"),
            new WorkspaceTextBuffer(excluded, "# excluded open needle", true) };
        var result = await service.FindAsync(files.Root, "needle", true, open, token, workspaceFilter);
        AssertFiltered(result);

        if (HasAnchoredFolderSearch)
        {
            using var anchor = await service.CaptureFolderSearchRootAsync(files.Root, token);
            Assert.NotNull(anchor);
            Assert.True(WorkspaceSearchPathFilter.TryParse("**/*.ps1; !archive/**", out var scopeFilter, out _));
            var scoped = await anchor.FindAsync(Path.Combine(files.Root, "scripts"), "needle", true, open, token, scopeFilter);
            AssertFiltered(scoped);
            Assert.Equal(new[] { "current/Live.PS1", "Root.ps1" }, scoped.Matches.Select(match => match.RelativePath));
            Assert.All(scoped.Matches, match => Assert.NotNull(match.Identity));
        }

        void AssertFiltered(WorkspaceTextSearchResults found)
        {
            Assert.False(found.ResultLimitReached);
            Assert.False(found.ScanLimitReached);
            Assert.Equal(0, found.SkippedItems);
            Assert.Collection(found.Matches,
                match => Assert.Equal((draft, true), (match.FullPath, match.FromDraft)),
                match => Assert.Equal((disk, false), (match.FullPath, match.FromDraft)));
        }
    }

    [Fact]
    public async Task SearchUsesLiteralTextAndOriginalMixedLineLocations()
    {
        var token = TestContext.Current.CancellationToken;
        using var files = new SearchFiles();
        var disk = files.Write("source/01-Station.ps1", "[north]\r\n  [NORTH] [north]\rother\n", Encoding.Unicode);
        var draft = files.Write("source/02-Module.psm1", "[north] old disk");
        var clean = files.Write("source/03-Open.ps1", "# changed on disk [north]");
        var draftText = "# draft\r\n  [north] only draft";
        var ignored = files.Write("obj/Generated.ps1", "[north] not a match");
        files.Write("unrelated.exe", "[north] binary path");
        var service = new WorkspaceTextSearch();

        var result = await service.FindAsync(files.Root, "[north]", matchCase: false,
            [new(draft, draftText, true), new(ignored, "[north] ignored draft", true), new(clean, "# clean [north]", false)], token);
        Assert.False(result.ResultLimitReached);
        Assert.False(result.ScanLimitReached);
        Assert.Equal(0, result.SkippedItems);
        Assert.Collection(result.Matches,
            row => Assert.Equal((disk, 1, 1, "[north]", false), (row.FullPath, row.Line, row.Column, row.MatchedText, row.FromDraft)),
            row => Assert.Equal((disk, 2, 3, "[NORTH]", false), (row.FullPath, row.Line, row.Column, row.MatchedText, row.FromDraft)),
            row => Assert.Equal((disk, 2, 11, "[north]", false), (row.FullPath, row.Line, row.Column, row.MatchedText, row.FromDraft)),
            row => Assert.Equal((draft, 2, 3, "[north]", true), (row.FullPath, row.Line, row.Column, row.MatchedText, row.FromDraft)),
            row => Assert.Equal((clean, "# clean [north]", "OPEN TAB"), (row.FullPath, row.SourceLine, row.SourceBadge)));
        var openDraft = result.Matches[^2];
        Assert.Equal(11, openDraft.LocateIn(draftText));
        Assert.Equal(10, openDraft.LocateIn(draftText.Replace("\r\n", "\r", StringComparison.Ordinal)));
        Assert.Null(openDraft.LocateIn(draftText + " edited"));
        Assert.Null(openDraft.LocateIn("# front insertion\n" + draftText));
        Assert.Null(openDraft.LocateIn(draftText + "\n" + new string('x', WorkspaceTextMatch.MaxSourceCharacters)));
        Assert.DoesNotContain(result.Matches, row => row.After.Contains("old disk", StringComparison.Ordinal));

        var strict = await service.FindAsync(files.Root, "[NORTH]", matchCase: true, [new(draft, draftText, true)], token);
        Assert.Equal(3, Assert.Single(strict.Matches).Column);
    }

    [Fact]
    public async Task SeparatelyReportsLargeFilesLongLinesAndTheResultCap()
    {
        var token = TestContext.Current.CancellationToken;
        using var files = new SearchFiles();
        files.Write("00-Large.ps1", new string('x', 512 * 1024 + 1));
        files.Write("01-Long-line.ps1", new string('x', 10000) + "searchable\rsearchable");
        files.Write("02-Binary.txt", "\0searchable");
        files.Write("03-Many.ps1", string.Concat(Enumerable.Repeat("searchable\n", 300)));
        var result = await new WorkspaceTextSearch().FindAsync(files.Root, "searchable", matchCase: false, [], token);
        Assert.True(result.ResultLimitReached);
        Assert.True(result.ScanLimitReached);
        Assert.Equal(2, result.SkippedItems);
        Assert.Equal(250, result.Matches.Count);
        Assert.Equal(2, result.Matches[0].Line);
        Assert.EndsWith("01-Long-line.ps1", result.Matches[0].RelativePath);
        Assert.Equal(249, result.Matches[^1].Line);
    }

    [Fact]
    public async Task DoesNotReadLinkedFilesOrDirectoriesOrOutsideDrafts()
    {
        if (OperatingSystem.IsWindows()) return;

        var token = TestContext.Current.CancellationToken;
        using var inside = new SearchFiles();
        using var outside = new SearchFiles();
        var external = outside.Write("outside.ps1", "# marker");
        File.CreateSymbolicLink(Path.Combine(inside.Root, "linked.ps1"), external);
        Directory.CreateSymbolicLink(Path.Combine(inside.Root, "external"), outside.Root);
        var service = new WorkspaceTextSearch();
        var result = await service.FindAsync(inside.Root, "marker", matchCase: true, [new(external, "# marker", true)], token);
        Assert.Empty(result.Matches);
        Assert.False(result.ScanLimitReached);
        Assert.Null(await service.ReadSourceAsync(inside.Root, Path.Combine(inside.Root, "linked.ps1"), token));
        Assert.Null(await service.ReadSourceAsync(inside.Root, Path.Combine(inside.Root, "external", "outside.ps1"), token));
    }

    [Fact]
    public async Task ScopedSearchKeepsOpenBufferPrecedenceWithoutSearchingParentsOrAdjacentPaths()
    {
        var token = TestContext.Current.CancellationToken;
        using var files = new SearchFiles();
        var draft = files.Write("scripts/target/match.ps1", "# needle on disk");
        var nested = files.Write("scripts/target/nested/match.ps1", "# needle in descendant");
        var sibling = files.Write("scripts/target-more/match.ps1", "# needle in sibling");
        files.Write("scripts/match.ps1", "# needle in parent");
        var ignored = files.Write("scripts/target/obj/match.ps1", "# needle in excluded subtree");
        var scope = Path.GetDirectoryName(draft)!;
        var service = new WorkspaceTextSearch();
        using var anchor = await service.CaptureFolderSearchRootAsync(files.Root, token);
        if (!HasAnchoredFolderSearch)
        {
            Assert.Null(anchor);
            return;
        }
        Assert.NotNull(anchor);
        var result = await anchor.FindAsync(scope, "needle", true,
            [new(draft, "# open needle", true, "# needle on disk"), new(sibling, "# outside needle", true),
                new(ignored, "# excluded needle", true)], token);

        Assert.Collection(result.Matches,
            row => Assert.Equal((draft, "match.ps1", "# open needle", true), (row.FullPath, row.RelativePath, row.SourceLine, row.FromDraft)),
            row => Assert.Equal((nested, "nested/match.ps1", "# needle in descendant", false),
                (row.FullPath, row.RelativePath, row.SourceLine, row.FromDraft)));
        await Assert.ThrowsAsync<IOException>(async () => await anchor.FindAsync(Path.GetDirectoryName(ignored)!, "needle", true, [], token));
        await Assert.ThrowsAsync<IOException>(async () => await anchor.FindAsync(Path.GetDirectoryName(files.Root)!, "needle", true, [], token));
    }

    [Fact]
    public async Task ScopedSearchRejectsNonLinkFolderBeneathALinkAndDoesNotOverlayLinkedBuffers()
    {
        if (!HasAnchoredFolderSearch || OperatingSystem.IsWindows()) return;

        var token = TestContext.Current.CancellationToken;
        using var inside = new SearchFiles();
        using var outside = new SearchFiles();
        var direct = inside.Write("scope/match.ps1", "# needle");
        var external = outside.Write("ordinary/match.ps1", "# needle outside");
        Directory.CreateSymbolicLink(Path.Combine(inside.Root, "alias"), outside.Root);
        Directory.CreateSymbolicLink(Path.Combine(inside.Root, "scope", "alias"), outside.Root);
        var linkedFile = Path.Combine(inside.Root, "scope", "link.ps1");
        File.CreateSymbolicLink(linkedFile, external);
        var linkedBuffer = Path.Combine(inside.Root, "scope", "alias", "ordinary", "match.ps1");
        var service = new WorkspaceTextSearch();
        using var anchor = await service.CaptureFolderSearchRootAsync(inside.Root, token);
        Assert.NotNull(anchor);

        var results = await anchor.FindAsync(Path.GetDirectoryName(direct)!, "needle", true,
            [new(linkedFile, "# needle in a linked draft", true), new(linkedBuffer, "# needle in another linked draft", true)],
            token);
        Assert.Equal(direct, Assert.Single(results.Matches).FullPath);
        var indirectScope = Path.Combine(inside.Root, "alias", "ordinary");
        await Assert.ThrowsAsync<IOException>(async () => await anchor.FindAsync(indirectScope, "needle", true, [], token));
        Assert.Null(await anchor.ReadSourceAsync(indirectScope, Path.Combine(indirectScope, "match.ps1"), token));
    }

    internal static bool IsSupportedLinux => OperatingSystem.IsLinux() &&
        RuntimeInformation.ProcessArchitecture is Architecture.Arm64 or Architecture.X64;
    internal static bool HasAnchoredFolderSearch =>
        IsSupportedLinux || (OperatingSystem.IsMacOS() && RuntimeInformation.ProcessArchitecture == Architecture.Arm64) ||
        (OperatingSystem.IsWindows() && RuntimeInformation.ProcessArchitecture is Architecture.X64 or Architecture.Arm64 &&
            new DriveInfo(Path.GetPathRoot(Path.GetTempPath())!).DriveType == DriveType.Fixed &&
            new DriveInfo(Path.GetPathRoot(Path.GetTempPath())!).DriveFormat == "NTFS");

    [Fact]
    public async Task LinuxDoesNotCaptureAWorkspaceThroughAFinalSymlink()
    {
        if (!IsSupportedLinux) return;

        var token = TestContext.Current.CancellationToken;
        using var files = new SearchFiles();
        var target = Path.Combine(files.Root, "actual");
        Directory.CreateDirectory(target);
        var alias = Path.Combine(files.Root, "alias");
        Directory.CreateSymbolicLink(alias, target);
        var service = new WorkspaceTextSearch();
        using var anchor = await service.CaptureFolderSearchRootAsync(target, token);
        Assert.NotNull(anchor);
        Assert.Null(await service.CaptureFolderSearchRootAsync(alias, token));
    }

    [Fact]
    public async Task LinuxNativeScopeClosesItsPinnedRootAndTransientReadHandles()
    {
        if (!IsSupportedLinux) return;

        const string text = "# needle";
        var token = TestContext.Current.CancellationToken;
        using var files = new SearchFiles();
        var file = files.Write("target/match.ps1", text);
        var folder = Path.GetDirectoryName(file)!;
        Assert.False(LinuxHoldsDescriptor(files.Root));
        var anchor = await new WorkspaceTextSearch().CaptureFolderSearchRootAsync(files.Root, token);
        Assert.NotNull(anchor);
        using (anchor)
        {
            Assert.True(LinuxHoldsDescriptor(files.Root));
            var result = Assert.Single((await anchor.FindAsync(folder, "needle", true, [], token)).Matches);
            var source = await anchor.ReadSourceAsync(folder, result.FullPath, token);
            Assert.NotNull(source);
            Assert.Equal(text, source.Text);
            Assert.Equal(result.Identity, source.Identity);
            Assert.False(LinuxHoldsDescriptor(folder));
            Assert.False(LinuxHoldsDescriptor(file));
        }
        Assert.False(LinuxHoldsDescriptor(files.Root));
        await Assert.ThrowsAsync<IOException>(() => anchor.FindAsync(folder, "needle", true, [], token));
    }

    internal static bool LinuxHoldsDescriptor(string path)
    {
        foreach (var name in Directory.EnumerateFileSystemEntries("/proc/self/fd"))
        {
            try
            {
                if (new FileInfo(name).LinkTarget == path) return true;
            }
            catch (FileNotFoundException) { }
        }
        return false;
    }

    [Fact]
    public async Task LinuxScopedSearchDoesNotCrossARealProcMount()
    {
        if (!IsSupportedLinux) return;

        var token = TestContext.Current.CancellationToken;
        using var anchor = await new WorkspaceTextSearch().CaptureFolderSearchRootAsync("/", token);
        Assert.NotNull(anchor);
        await Assert.ThrowsAsync<IOException>(async () => await anchor.FindAsync("/proc", "needle", true, [], token));
        Assert.Null(await anchor.ReadSourceAsync("/proc", "/proc/psa-probe.txt", token));
    }

    [Fact]
    public async Task LinuxKeepsCaseDistinctFilesAndUsesOnlyTheMatchingDirtyBuffer()
    {
        if (!IsSupportedLinux) return;

        var token = TestContext.Current.CancellationToken;
        using var files = new SearchFiles();
        var upper = files.Write("target/Station.ps1", "# upper needle");
        var lower = files.Write("target/station.ps1", "# lower needle");
        Assert.Equal(2, Directory.GetFiles(Path.GetDirectoryName(upper)!).Length);
        using var anchor = await new WorkspaceTextSearch().CaptureFolderSearchRootAsync(files.Root, token);
        Assert.NotNull(anchor);
        var result = await anchor.FindAsync(Path.GetDirectoryName(upper)!, "needle", true,
            [new(upper, "# dirty needle", true, "# upper needle")], token);
        Assert.Collection(result.Matches,
            row => Assert.Equal((upper, "# dirty needle", true), (row.FullPath, row.SourceLine, row.FromDraft)),
            row => Assert.Equal((lower, "# lower needle", false), (row.FullPath, row.SourceLine, row.FromDraft)));
    }

    [Fact]
    public async Task LinuxScopedReadRejectsAnUnattachedFifo()
    {
        if (!IsSupportedLinux) return;

        var token = TestContext.Current.CancellationToken;
        using var files = new SearchFiles();
        var folder = Path.Combine(files.Root, "target");
        Directory.CreateDirectory(folder);
        var fifo = Path.Combine(folder, "Unattached.ps1");
        Assert.Equal(0, MakeFifo(fifo, 0x180));
        using var anchor = await new WorkspaceTextSearch().CaptureFolderSearchRootAsync(files.Root, token);
        Assert.NotNull(anchor);
        Assert.Null(await anchor.ReadSourceAsync(folder, fifo, token).WaitAsync(TimeSpan.FromSeconds(3), token));
    }

    [Fact]
    public async Task RecreatingTheSameCanonicalRootDoesNotRevalidateItsPinnedIdentity()
    {
        if (!HasAnchoredFolderSearch) return;

        var token = TestContext.Current.CancellationToken;
        using var files = new SearchFiles();
        var original = files.Write("work/target/match.ps1", "# needle\n# original");
        var root = Path.Combine(files.Root, "work");
        var scope = Path.Combine(root, "target");
        using var anchor = await new WorkspaceTextSearch().CaptureFolderSearchRootAsync(root, token);
        Assert.NotNull(anchor);
        Assert.Single((await anchor.FindAsync(scope, "needle", true, [], token)).Matches);
        Directory.Move(root, Path.Combine(files.Root, "parked"));
        files.Write("work/target/match.ps1", "# needle\n# replaced");
        await Assert.ThrowsAsync<IOException>(async () => await anchor.FindAsync(scope, "needle", true, [], token));
        await Assert.ThrowsAsync<IOException>(async () => await anchor.ReadSourceAsync(scope, original, token));
    }

    internal static string CanonicalFixtureRoot(string path) =>
        OperatingSystem.IsMacOS() && path.StartsWith("/var/", StringComparison.Ordinal) ? "/private" + path : path;

    [Fact]
    public async Task UnattachedUnixFifoDoesNotBlockSearchOrSpecificRead()
    {
        if (!OperatingSystem.IsMacOS() && !OperatingSystem.IsLinux()) return;

        var token = TestContext.Current.CancellationToken;
        using var files = new SearchFiles();
        var path = Path.Combine(files.Root, "Unattached.ps1");
        Assert.Equal(0, MakeFifo(path, Convert.ToUInt32("600", 8)));
        var service = new WorkspaceTextSearch();
        var deadline = TimeSpan.FromSeconds(3);
        var result = await service.FindAsync(files.Root, "searchable", matchCase: true, [], token).WaitAsync(deadline, token);
        Assert.Empty(result.Matches);
        Assert.Equal(1, result.SkippedItems);
        Assert.Null(await service.ReadSourceAsync(files.Root, path, token).WaitAsync(deadline, token));
    }

    [DllImport("libc", EntryPoint = "mkfifo")]
    private static extern int MakeFifo([MarshalAs(UnmanagedType.LPUTF8Str)] string path, uint mode);

    private sealed class SearchFiles : IDisposable
    {
        private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("psa-text-search-");
        public string Root => CanonicalFixtureRoot(_directory.FullName);

        public string Write(string relative, string text, Encoding? encoding = null)
        {
            var path = Path.Combine(Root, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, text, encoding ?? Encoding.UTF8);
            return path;
        }

        public void Dispose() => _directory.Delete(recursive: true);
    }
}
