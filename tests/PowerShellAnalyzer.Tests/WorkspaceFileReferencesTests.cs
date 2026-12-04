using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class WorkspaceFileReferencesTests
{
    [Fact]
    public async Task MatchesOnlyTheExactScriptPathAcrossDraftsAndScriptRoots()
    {
        using var fixture = new Files();
        var target = fixture.Write("Tools/Pulse.ps1", "'target'");
        fixture.Write("Reports/Pulse.ps1", "'not the target'");
        var caller = fixture.Write("Reports/Report.ps1", "# older on-disk version");
        const string draft = "# local change\r\n. \"${PSScriptRoot}/../Tools/Pulse.ps1\"\r\n" +
            "if ($true) { & \"$PSScriptRoot/../Tools/Pulse.ps1\" }\r\n" +
            "& \"$PSScriptRoot/Pulse.ps1\"\r\n& '../Tools/Pulse.ps1'\r\n" +
            "'../Tools/Pulse.ps1'\r\n# . \"$PSScriptRoot/../Tools/Pulse.ps1\"\r\n" +
            "$dynamic = 'Pulse.ps1'; & \"$PSScriptRoot/../Tools/$dynamic\"\r\n" +
            "& \"$PSScriptRoot/../Loophole/../Tools/Pulse.ps1\"\r\n";
        var source = fixture.Source(caller, draft, fromDraft: true);
        var second = fixture.Add("Joined.ps1", "& (Join-Path $PSScriptRoot 'Tools/Pulse.ps1')");
        var result = Assert.IsType<WorkspaceReferences>(await fixture.Find(target, second, source));
        Assert.Equal(["Script call", "Dot-source", "Script call"], result.Entries.Select(site => site.Kind));
        Assert.Equal("(Join-Path $PSScriptRoot 'Tools/Pulse.ps1')", TextOf(result.Entries[0]));
        Assert.Equal("\"${PSScriptRoot}/../Tools/Pulse.ps1\"", TextOf(result.Entries[1]));
        Assert.Equal((2, 3), (result.Entries[1].Line, result.Entries[1].Column));
        Assert.Equal((3, 16), (result.Entries[2].Line, result.Entries[2].Column));
        Assert.Same(source.Buffer, result.Entries[1].Source.Buffer);
        Assert.True(await result.AnchorWitness!.IsCurrentAsync(Token));
        await File.AppendAllTextAsync(target, "\n# replaced contents", Token);
        Assert.False(await result.AnchorWitness.IsCurrentAsync(Token));
    }

    [Fact]
    public async Task FollowsOnlyAnAdjacentLiteralPathAssignmentInTheSameStatementBlock()
    {
        using var fixture = new Files();
        var target = fixture.Write("Tools/Pulse.ps1", "throw 'do not run'");
        var caller = fixture.Add("Reports/Run.ps1", """
            $tool = Join-Path -Path $PSScriptRoot -ChildPath '../Tools/Pulse.ps1'
            . $TOOL

            function Invoke-Report {
                if ($true) {
                    $tool = "${PSScriptRoot}/../Tools/Pulse.ps1"; & ${tool}
                }
            }

            $tool = (Join-Path $PSScriptRoot '../Tools/Pulse.ps1')
            & $tool
            & $tool
            $tool = "$PSScriptRoot/../Tools/Pulse.ps1"
            if ($true) { & $tool }
            $tool = "$PSScriptRoot/../Tools/Pulse.ps1"
            $tool += '.different'; & $tool
            $tool = "$PSScriptRoot/../Tools/Pulse.ps1"
            & $script:tool
            $script:tool = "$PSScriptRoot/../Tools/Pulse.ps1"
            & $tool
            $tool = '../Tools/Pulse.ps1'; & $tool
            $tool = Join-Path $PSScriptRoot ('../Tools/' + 'Pulse.ps1'); & $tool
            $tool = Join-Path -Resolve $PSScriptRoot '../Tools/Pulse.ps1'; & $tool
            $tool = "$PSScriptRoot/../Tools/Pulse.ps1"
            & $tool &
            """);
        var shadowed = fixture.Add("Shadow.ps1", """
            function Join-Path { throw 'do not run' }
            $tool = Join-Path $PSScriptRoot 'Tools/Pulse.ps1'; & $tool
            $tool = Microsoft.PowerShell.Management\Join-Path $PSScriptRoot 'Tools/Pulse.ps1'; & $tool
            """);
        var result = Assert.IsType<WorkspaceReferences>(await fixture.Find(target, caller, shadowed));
        Assert.Equal(["Dot-source", "Script call", "Script call", "Script call"], result.Entries.Select(site => site.Kind));
        Assert.Equal(["$TOOL", "${tool}", "$tool", "$tool"], result.Entries.Select(TextOf));
        Assert.Equal([2, 6, 11, 3], result.Entries.Select(site => site.Line));
        Assert.Equal(0, result.SkippedSources);
    }

    [Fact]
    public async Task FindsModuleDirectivesAndManifestEdgesWithoutLoadingModuleCode()
    {
        using var fixture = new Files();
        var marker = Path.Combine(fixture.Root, "must-not-exist");
        var target = fixture.Write("Modules/Survey.psm1", $"[IO.File]::WriteAllText({Quote(marker)}, 'do not load')\n");
        var consumer = fixture.Add("Reports/Report.ps1", $"#Requires -Modules {Quote(target)}\r\n" +
            "using module '../Modules/Survey.psm1'\r\n" +
            "Microsoft.PowerShell.Core\\Import-Module -Force -Name \"$PSScriptRoot/../Modules/Survey.psm1\"\r\n" +
            "Import-Module './Survey.psm1'\r\nImport-Module Survey\r\n" +
            "Import-Module -FullyQualifiedName @{ModuleName=\"$PSScriptRoot/../Modules/Survey.psm1\"; ModuleVersion='1.0'}\r\n" +
            $"Import-Module -Name @{{ModuleName={Quote(target)}; ModuleVersion='1.0'}}\r\n");
        var manifest = fixture.Add("Modules/Bundle.psd1", "@{ ModuleVersion = '1.0'; RootModule = 'Survey.psm1'\n" +
            "NestedModules = @('./Survey.psm1'); RequiredModules = @(@{ModuleName='./Survey.psm1';ModuleVersion='1.0'}) }");
        var shadowed = fixture.Add("Shadow.ps1", "function Import-Module {}\nImport-Module \"$PSScriptRoot/Modules/Survey.psm1\"");
        var result = Assert.IsType<WorkspaceReferences>(await fixture.Find(target, manifest, consumer, shadowed));
        Assert.Equal(["Manifest root", "Nested module", "Required module", "Requires module", "Using module", "Import module", "Import module"],
            result.Entries.Select(site => site.Kind));
        Assert.Equal((2, 14), (result.Entries[4].Line, result.Entries[4].Column));
        Assert.Equal("'../Modules/Survey.psm1'", TextOf(result.Entries[4]));
        Assert.Equal(Quote(target), TextOf(result.Entries[3]));
        Assert.Equal("\"$PSScriptRoot/../Modules/Survey.psm1\"", TextOf(result.Entries[6]));
        Assert.False(File.Exists(marker));
    }

    [Fact]
    public async Task ReadsLiteralDataArgumentsAndRejectsWildcardAndLinkedPaths()
    {
        using var fixture = new Files();
        var target = fixture.Write("Config [West]/Telemetry.json", "{}");
        var reader = fixture.Add("Reports/Read.ps1", "Get-Content -Raw -LiteralPath \"$PSScriptRoot/../Config [West]/Telemetry.json\" | ConvertFrom-Json\n" +
            "Get-Content -Path \"$PSScriptRoot/../Config [West]/Telemetry.json\" -Raw\n" +
            "$dataPath = Join-Path $PSScriptRoot '../Config [West]/Telemetry.json'\n" +
            "$report = Get-Content -LiteralPath $dataPath -Raw | ConvertFrom-Json\n" +
            "$dataPath = Join-Path $PSScriptRoot '../Config [West]/Telemetry.json'\n" +
            "Get-Content -Path $dataPath -Raw\n" +
            "Write-Output \"Get-Content -LiteralPath $PSScriptRoot/../Config [West]/Telemetry.json\"\n");
        var result = Assert.IsType<WorkspaceReferences>(await fixture.Find(target, reader));
        Assert.Equal(["Read file", "Read file"], result.Entries.Select(site => site.Kind));
        Assert.Equal(["\"$PSScriptRoot/../Config [West]/Telemetry.json\"", "$dataPath"], result.Entries.Select(TextOf));

        if (!OperatingSystem.IsWindows())
        {
            var link = Path.Combine(fixture.Root, "Alias.json");
            File.CreateSymbolicLink(link, target);
            Assert.Null(await fixture.Find(link, reader));
            var linkSource = Path.Combine(fixture.Root, "LinkedReader.ps1");
            File.CreateSymbolicLink(linkSource, reader.Path!);
            var source = fixture.Source(linkSource, $"Get-Content -LiteralPath {Quote(target)}", fromDraft: true);
            var fromLink = Assert.IsType<WorkspaceReferences>(await fixture.Find(target, source));
            Assert.Empty(fromLink.Entries);
            Assert.Equal(1, fromLink.SkippedSources);
        }
    }

    [Fact]
    public async Task FindsManifestInputAndAssemblySitesWithoutResolvingTheDependencies()
    {
        using var fixture = new Files();
        var asset = fixture.Write("Modules/relay.format.ps1xml", "not loaded at search time");
        var assembly = fixture.Write("Modules/Relay.dll", "not a native or managed library");
        var manifest = fixture.Add("Modules/Relay.psd1", "@{ ModuleVersion='1.0'; FormatsToProcess=@('relay.format.ps1xml'); " +
            "RequiredAssemblies=@('Relay.dll') }");
        var caller = fixture.Add("Reports/Run.ps1", $"using assembly {Quote(assembly)}\n'never invoked by search'");
        var assetSites = Assert.IsType<WorkspaceReferences>(await fixture.Find(asset, manifest, caller));
        Assert.Equal("Manifest input", Assert.Single(assetSites.Entries).Kind);
        var assemblySites = Assert.IsType<WorkspaceReferences>(await fixture.Find(assembly, manifest, caller));
        Assert.Equal(["Manifest input", "Using assembly"], assemblySites.Entries.Select(site => site.Kind));
        Assert.Equal(Quote(assembly), TextOf(assemblySites.Entries[^1]));
    }

    [Fact]
    public async Task ReportsIncompleteResultsForUnparseableSourceAndRejectsAnOutsideTarget()
    {
        using var fixture = new Files();
        using var outside = new Files();
        var target = fixture.Write("Script.ps1", "'target'");
        var malformed = fixture.Add("Draft.ps1", "using module '\n");
        var result = Assert.IsType<WorkspaceReferences>(await fixture.Find(target, malformed));
        Assert.Empty(result.Entries);
        Assert.Equal(1, result.SkippedSources);
        Assert.Null(await fixture.Find(outside.Write("Script.ps1", "'other'"), malformed));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => WorkspaceFileReferences.FindAsync(fixture.Root,
            target, new([malformed], 0, false), new(true)));
    }

    private static string TextOf(WorkspaceReference site) => site.Source.Text.Substring(site.Offset, site.Length);
    private static string Quote(string path) => "'" + path.Replace("'", "''", StringComparison.Ordinal) + "'";
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private sealed class Files : IDisposable
    {
        private readonly DirectoryInfo _directory = Directory.CreateDirectory(Path.Combine(TestPaths.FindRepoRoot(), "Agentworking",
            $"file-refs-{Guid.NewGuid():N}"));
        public string Root => _directory.FullName;

        public string Write(string relative, string text)
        {
            var file = Path.Combine(Root, relative.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, text);
            return file;
        }

        public WorkspaceSource Add(string relative, string text) => Source(Write(relative, text), text);

        public WorkspaceSource Source(string path, string text, bool fromDraft = false)
        {
            var relative = Path.GetRelativePath(Root, path);
            return new(path, relative, text, fromDraft ? new(Path.GetFileName(path), path, text, false) : null);
        }

        public Task<WorkspaceReferences?> Find(string target, params WorkspaceSource[] sources) =>
            WorkspaceFileReferences.FindAsync(Root, target, new(sources, 0, false), Token);

        public void Dispose() => _directory.Delete(recursive: true);
    }
}
