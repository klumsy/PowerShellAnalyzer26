using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Application.Services;
using PowerShellAnalyzer.Infrastructure;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class WorkspaceDiagnosticsServiceTests
{
    [Fact]
    public async Task ScopedScanUsesTheExactFileOrSubtreeWithoutReadingSiblingScripts()
    {
        var token = TestContext.Current.CancellationToken;
        var root = Directory.CreateTempSubdirectory("psa-diagnostic-scope-");
        try
        {
            var north = root.CreateSubdirectory("North");
            var file = Path.Combine(north.FullName, "Relay.ps1");
            var nested = Path.Combine(north.CreateSubdirectory("Config").FullName, "Relay.psd1");
            var neighbor = Path.Combine(root.CreateSubdirectory("Northern").FullName, "Relay.ps1");
            await File.WriteAllTextAsync(file, "'saved content is valid'", token);
            await File.WriteAllTextAsync(nested, "@{ RootModule = 'Missing.psm1'", token);
            await File.WriteAllTextAsync(neighbor, "Write-Output @", token);
            await File.WriteAllTextAsync(Path.Combine(north.FullName, "Readme.md"), "Write-Output @", token);
            var drafts = new[]
            {
                new WorkspaceSymbolBuffer("Relay.ps1", file, "using module './Absent.psm1'\nWrite-Output @", true),
                new WorkspaceSymbolBuffer("Relay.ps1", neighbor, "Write-Output @", false),
                new WorkspaceSymbolBuffer("Untitled", null, "Write-Output @", false),
            };
            var diagnostics = WithParser(new PowerShellScriptParseService());
            var folderScope = Assert.IsType<WorkspaceDiagnosticTarget>(WorkspaceDiagnosticTarget.Create(root.FullName, north.FullName, true));
            Assert.False(folderScope.Contains(neighbor));
            var folder = await diagnostics.ScanAsync(root.FullName, drafts, token, folderScope);
            Assert.Equal(2, folder.ParsedSources);
            Assert.Equal(1, folder.SyntaxOnlySources);
            Assert.Equal(new[] { file, nested }, folder.Reports.Select(report => report.Source.Path));
            Assert.Same(drafts[0], folder.Reports[0].Source.Buffer);
            Assert.Equal(2, Assert.Single(folder.Reports[0].Parse.Issues).Line);

            var fileScope = Assert.IsType<WorkspaceDiagnosticTarget>(WorkspaceDiagnosticTarget.Create(root.FullName, nested, false));
            var single = await diagnostics.ScanAsync(root.FullName, drafts, token, fileScope);
            Assert.Equal(1, single.ParsedSources);
            Assert.Equal(nested, Assert.Single(single.Reports).Source.Path);
            Assert.Null(WorkspaceDiagnosticTarget.Create(north.FullName, neighbor, false));
        }
        finally { root.Delete(recursive: true); }
    }

    [Fact]
    public async Task ScanSeparatesUncheckedSourcesFromCheckedSourcesWithNoIssues()
    {
        var token = TestContext.Current.CancellationToken;
        var directory = Directory.CreateTempSubdirectory("psa-scan-coverage-");
        try
        {
            await File.WriteAllTextAsync(Path.Combine(directory.FullName, "Health.ps1"), "'healthy'", token);
            await File.WriteAllTextAsync(Path.Combine(directory.FullName, "Prerequisite.ps1"), "#requires -Modules example\nWrite-Output @", token);
            await File.WriteAllTextAsync(Path.Combine(directory.FullName, "RequiresContext.ps1"), "using `\nmodule $name\nWrite-Output @", token);
            await File.WriteAllBytesAsync(Path.Combine(directory.FullName, "Binary.ps1"), [0, 1, 2], token);
            await File.WriteAllTextAsync(Path.Combine(directory.FullName, "README.md"), "Write-Output @", token);
            await File.WriteAllTextAsync(Path.Combine(directory.CreateSubdirectory("obj").FullName, "Generated.ps1"), "Write-Output @", token);

            var scan = await WithParser(new PowerShellScriptParseService()).ScanAsync(directory.FullName, [], token);
            Assert.Equal(2, scan.ParsedSources);
            Assert.Equal(1, scan.SyntaxOnlySources);
            Assert.Equal(1, scan.SkippedByParser);
            Assert.Equal(1, scan.UnreadableSources);
            Assert.False(scan.LimitReached);
            var report = Assert.Single(scan.Reports);
            Assert.Equal("Prerequisite.ps1", report.Source.DisplayPath);
            Assert.True(report.Parse.IsSyntaxOnly);
            Assert.Equal(2, Assert.Single(report.Parse.Issues).Line);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task ScanCapsDiagnosticsAndStopsBeforeParsingMoreFiles()
    {
        var token = TestContext.Current.CancellationToken;
        var directory = Directory.CreateTempSubdirectory("psa-scan-budget-");
        try
        {
            await File.WriteAllTextAsync(Path.Combine(directory.FullName, "A.ps1"), "first", token);
            await File.WriteAllTextAsync(Path.Combine(directory.FullName, "B.ps1"), "second", token);
            var parser = new IssueFloodParser();

            var scan = await WithParser(parser).ScanAsync(directory.FullName, [], token);
            Assert.True(scan.LimitReached);
            Assert.Equal(1, scan.ParsedSources);
            Assert.Equal(["first"], parser.Checked);
            var report = Assert.Single(scan.Reports);
            Assert.Equal("A.ps1", report.Source.DisplayPath);
            Assert.Equal(2_000, report.Parse.Issues.Count);
            Assert.Equal(1, report.Parse.Issues[0].Line);
            Assert.Equal(2_000, report.Parse.Issues[^1].Line);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static WorkspaceDiagnosticsService WithParser(IScriptParseService parser) =>
        new(new WorkspaceSymbolIndex(new WorkspaceFileDiscovery(), new WorkspaceTextSearch(), new WorkspaceSymbolParser()), parser,
            new PowerShellWorkspaceRuleAnalyzer());

    private sealed class IssueFloodParser : IScriptParseService
    {
        internal List<string> Checked { get; } = [];

        public Task<ScriptParseResult?> ParseWorkspaceSourceAsync(string scriptText, CancellationToken cancellationToken = default)
        {
            Checked.Add(scriptText);
            return Task.FromResult<ScriptParseResult?>(new(Enumerable.Range(1, 2050).Reverse()
                .Select(line => new ParseIssue("Synthetic parser issue", line, 1, null, 0, 0)).ToArray(), [], false));
        }

        public Task<ScriptParseResult> ParseAsync(string scriptText, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<ScriptDelimiterMatch?> FindDelimiterMatchAsync(string scriptText, int caretOffset,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}
