using System.Diagnostics;
using System.Text;
using PowerShellAnalyzer.Infrastructure;

namespace PowerShellAnalyzer.Tests;

public sealed class WorkspaceGitTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;
    public static bool GitAvailable => (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator)
        .Any(entry => Path.IsPathFullyQualified(entry.Trim('"')) && File.Exists(Path.Combine(entry.Trim('"'),
            OperatingSystem.IsWindows() ? "git.exe" : "git")));

    [Fact]
    public void PorcelainRecordsKeepBothStatusesAndExactNulDelimitedNames()
    {
        var entries = Assert.IsAssignableFrom<IReadOnlyList<PowerShellAnalyzer.Application.Models.WorkspaceGitEntry>>(
            WorkspaceGitService.ParsePorcelain("MM inside/relay script.ps1\0R  inside/new file.ps1\0inside/old file.ps1\0" +
                "UU inside/conflict.ps1\0?? inside/subfolder/report.ps1\0?? other/skip.ps1\0?? inside/../escape.ps1\0", "inside/"));
        Assert.Equal(["relay script.ps1", "new file.ps1", "conflict.ps1", "subfolder/report.ps1"], entries.Select(entry => entry.Path));
        Assert.Equal(["M", "R", "!", "U"], entries.Select(entry => entry.Badge));
        Assert.Equal('M', entries[0].IndexStatus);
        Assert.Equal('M', entries[0].WorktreeStatus);
        Assert.Equal("old file.ps1", entries[1].OriginalPath);
        Assert.True(entries[2].IsConflict);
        Assert.Null(WorkspaceGitService.ParsePorcelain("R  inside/rename.ps1\0", "inside/"));
        Assert.Null(WorkspaceGitService.ParsePorcelain("MM inside/a.ps1", "inside/"));
    }

    [Fact(Skip = "Git is not installed on PATH.", SkipUnless = nameof(GitAvailable))]
    public async Task ReadsStatusAndExactHeadBlobWithoutChangingTheIndexOrWorkingTree()
    {
        using var fixture = new GitFixture();
        await fixture.InitializeAsync(Token);
        var changed = Path.Combine(fixture.Workspace, "relay [local].ps1");
        await File.WriteAllTextAsync(changed, "# staged relay\n", Token);
        await fixture.RunAsync(Token, "add", "area [release]/relay [local].ps1");
        await File.WriteAllTextAsync(changed, "# current relay\n", Token);
        await fixture.RunAsync(Token, "mv", "area [release]/apply.ps1", "area [release]/apply now.ps1");
        await File.WriteAllTextAsync(Path.Combine(fixture.Workspace, "new.ps1"), "# untracked\n", Token);
        await File.WriteAllTextAsync(Path.Combine(fixture.Workspace, "private.log"), "ignore\n", Token);
        await File.WriteAllTextAsync(Path.Combine(fixture.Root, "outside.ps1"), "do not list\n", Token);
        var index = Path.Combine(fixture.Root, ".git", "index");
        var originalIndex = await File.ReadAllBytesAsync(index, Token);

        var service = new WorkspaceGitService();
        var status = await service.ReadStatusAsync(fixture.Workspace, Token);
        Assert.Null(status.Error);
        Assert.Equal("area [release]/", status.RepositoryPrefix);
        Assert.NotNull(status.Head);
        Assert.Equal(3, status.Entries.Count);
        var relay = Assert.Single(status.Entries, entry => entry.Path == "relay [local].ps1");
        Assert.Equal('M', relay.IndexStatus);
        Assert.Equal('M', relay.WorktreeStatus);
        var renamed = Assert.Single(status.Entries, entry => entry.Badge == "R");
        Assert.Equal("apply now.ps1", renamed.Path);
        Assert.Equal("apply.ps1", renamed.OriginalPath);
        var baseline = await service.ReadBaselineAsync(status, relay.Path, Token);
        Assert.Equal("# committed relay\n$Signal = 10\n", baseline!.Text);
        Assert.Equal("# apply runner\n", (await service.ReadBaselineAsync(status, renamed.Path, Token))!.Text);
        Assert.Equal("", (await service.ReadBaselineAsync(status, "new.ps1", Token))!.Text);
        Assert.Null(await service.ReadBaselineAsync(status, "../outside.ps1", Token));
        Assert.Equal(originalIndex, await File.ReadAllBytesAsync(index, Token));
        Assert.Equal("# current relay\n", await File.ReadAllTextAsync(changed, Token));

        await fixture.RunAsync(Token, "add", "-A");
        await fixture.RunAsync(Token, "commit", "-m", "Move HEAD");
        Assert.Equal(baseline.Text, (await service.ReadBaselineAsync(status, relay.Path, Token))!.Text);
    }

    internal sealed class GitFixture : IDisposable
    {
        internal string Root { get; } = Directory.CreateDirectory(Path.Combine(TestPaths.FindRepoRoot(), "Agentworking",
            "workspace-git-" + Guid.NewGuid().ToString("N"))).FullName;

        internal string Workspace => Path.Combine(Root, "area [release]");

        internal async Task InitializeAsync(CancellationToken token)
        {
            Directory.CreateDirectory(Workspace);
            await File.WriteAllTextAsync(Path.Combine(Root, ".gitignore"), "*.log\n", token);
            await File.WriteAllTextAsync(Path.Combine(Workspace, "relay [local].ps1"), "# committed relay\n$Signal = 10\n", token);
            await File.WriteAllTextAsync(Path.Combine(Workspace, "apply.ps1"), "# apply runner\n", token);
            await RunAsync(token, "init");
            await RunAsync(token, "config", "core.autocrlf", "false");
            await RunAsync(token, "add", "-A");
            await RunAsync(token, "commit", "-m", "Committed fixture");
        }

        internal async Task RunAsync(CancellationToken token, params string[] args)
        {
            var start = new ProcessStartInfo("git")
            {
                WorkingDirectory = Root, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true
            };
            foreach (var key in start.Environment.Keys.Where(key => key.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase)).ToArray())
                start.Environment.Remove(key);
            start.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
            start.Environment["GIT_CONFIG_GLOBAL"] = Path.Combine(Root, "no-global-git-config");
            foreach (var arg in new[] { "-c", "user.name=PSA Test", "-c", "user.email=psa-test@example.net", "-c", "commit.gpgSign=false" }.Concat(args))
                start.ArgumentList.Add(arg);
            using var process = Process.Start(start)!;
            var error = process.StandardError.ReadToEndAsync(token);
            await process.StandardOutput.BaseStream.CopyToAsync(Stream.Null, token);
            await process.WaitForExitAsync(token);
            Assert.True(process.ExitCode == 0, await error);
        }

        public void Dispose() => Directory.Delete(Root, recursive: true);
    }
}
