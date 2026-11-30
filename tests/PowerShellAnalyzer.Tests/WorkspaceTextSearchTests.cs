using System.Text;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Infrastructure;

namespace PowerShellAnalyzer.Tests;

public sealed class WorkspaceTextSearchTests
{
    [Fact]
    public async Task SearchUsesLiteralTextAndOriginalMixedLineLocations()
    {
        var token = TestContext.Current.CancellationToken;
        using var files = new SearchFiles();
        var disk = files.Write("source/01-Station.ps1", "[north]\r\n  [NORTH] [north]\rother\n", Encoding.Unicode);
        var draft = files.Write("source/02-Module.psm1", "[north] old disk");
        var draftText = "# draft\r\n  [north] only draft";
        var ignored = files.Write("obj/Generated.ps1", "[north] not a match");
        files.Write("unrelated.exe", "[north] binary path");
        var service = new WorkspaceTextSearch();

        var result = await service.FindAsync(files.Root, "[north]", matchCase: false,
            [new(draft, draftText), new(ignored, "[north] ignored draft")], token);
        Assert.False(result.ResultLimitReached);
        Assert.False(result.ScanLimitReached);
        Assert.Equal(0, result.SkippedItems);
        Assert.Collection(result.Matches,
            row => Assert.Equal((disk, 1, 1, "[north]", false), (row.FullPath, row.Line, row.Column, row.MatchedText, row.FromDraft)),
            row => Assert.Equal((disk, 2, 3, "[NORTH]", false), (row.FullPath, row.Line, row.Column, row.MatchedText, row.FromDraft)),
            row => Assert.Equal((disk, 2, 11, "[north]", false), (row.FullPath, row.Line, row.Column, row.MatchedText, row.FromDraft)),
            row => Assert.Equal((draft, 2, 3, "[north]", true), (row.FullPath, row.Line, row.Column, row.MatchedText, row.FromDraft)));
        Assert.True(result.Matches[^1].StillMatches(draftText));
        Assert.True(result.Matches[^1].StillMatches(draftText.Replace("\r\n", "\r", StringComparison.Ordinal)));
        Assert.False(result.Matches[^1].StillMatches(draftText + " edited"));
        Assert.False(result.Matches[^1].StillMatches("# front insertion\n" + draftText));
        Assert.DoesNotContain(result.Matches, row => row.After.Contains("old disk", StringComparison.Ordinal));

        var strict = await service.FindAsync(files.Root, "[NORTH]", matchCase: true, [new(draft, draftText)], token);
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
        var result = await service.FindAsync(inside.Root, "marker", matchCase: true, [new(external, "# marker")], token);
        Assert.Empty(result.Matches);
        Assert.False(result.ScanLimitReached);
    }

    private sealed class SearchFiles : IDisposable
    {
        private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("psa-text-search-");
        public string Root => _directory.FullName;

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
