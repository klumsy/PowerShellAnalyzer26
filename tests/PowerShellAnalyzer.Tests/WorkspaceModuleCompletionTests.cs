using System.Management.Automation;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class WorkspaceModuleCompletionTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;
    private const string RuntimeImport = "Import-Module -Name \"$PSScriptRoot/Route.psm1\" -Force\n";
    private const string UsingManifest = "using module './Network.psd1'\n";
    private const string Definition = """
        $script:RegionName = 'Blue'
        function Get-PsaRouteStatus { param([ValidateSet('East Lab','East Edge','West')][string]$Region, [string]$RouteId) }
        function Get-PsaRoutePrivate { param($Machine) }
        function Get-PsaRouteHiddenByManifest { }
        Set-Alias gpRoute Get-PsaRouteStatus
        Export-ModuleMember -Function Get-PsaRouteStatus, Get-PsaRouteHiddenByManifest -Alias gpRoute
        """;
    private const string Manifest = """
        @{
          RootModule = 'Route.psm1'
          ModuleVersion = '1.0.0'
          FunctionsToExport = @('Get-PsaRouteStatus')
          AliasesToExport = @('gpRoute')
          CmdletsToExport = @()
          PrivateData = @{ PSData = @{ Tags = @('Telemetry') } }
        }
        """;

    [Theory]
    [InlineData("Get-PsaRouteSt", true)]
    [InlineData("Network\\Get-PsaRouteStatus -Region Ea", true)]
    [InlineData("[ProbeWorkspaceX]::", false)]
    [InlineData("[ProbeWorkspaceX]::new().Loc", false)]
    [InlineData("Get-Item $source.Ful", false)]
    public void OnlyTheCommandExportRouteMasksTheModulePreamble(string context, bool masked)
    {
        var source = UsingManifest + context;
        Assert.Equal(masked, WorkspaceModuleCompletion.MaskForCommandCompletion(source, source.Length) is not null);
    }

    [Fact]
    public void CaseDistinctWorkspaceDoesNotAdmitASiblingOnUnix()
    {
        if (OperatingSystem.IsWindows()) return;
        var root = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "CaseSensitiveWorkspace"));
        var sibling = Path.Combine(Path.GetDirectoryName(root)!, "casesensitiveworkspace", "Route.psm1");
        Assert.False(WorkspaceModuleExports.IsInside(root, sibling));
    }

    [Theory]
    [InlineData(RuntimeImport, "Get-PsaRouteSt^Typo # suffix", "Get-PsaRouteStTypo", "Get-PsaRouteStatus", CompletionKind.Command)]
    [InlineData(RuntimeImport + "$tag = 'lab'\n", "Get-Date | Get-PsaRouteSt^Typo", "Get-PsaRouteStTypo", "Get-PsaRouteStatus", CompletionKind.Command)]
    [InlineData(RuntimeImport + "$tag = 'lab'\n", "$tag | Get-PsaRouteStatus -Ro^Typo", "-RoTypo", "-RouteId", CompletionKind.ParameterName)]
    [InlineData(UsingManifest, "Get-PsaRouteSt^Typo # suffix", "Get-PsaRouteStTypo", "Get-PsaRouteStatus", CompletionKind.Command)]
    [InlineData(UsingManifest, "gpRo^Typo # suffix", "gpRoTypo", "gpRoute", CompletionKind.Command)]
    [InlineData(UsingManifest, "gpRoute -Re^Typo # suffix", "-ReTypo", "-Region", CompletionKind.ParameterName)]
    [InlineData(UsingManifest, "Network\\Get-PsaRouteSt^Typo # suffix", "Network\\Get-PsaRouteStTypo", "Network\\Get-PsaRouteStatus", CompletionKind.Command)]
    [InlineData(UsingManifest, "Network\\Get-PsaRouteStatus -Re^Typo # suffix", "-ReTypo", "-Region", CompletionKind.ParameterName)]
    [InlineData(UsingManifest, "Network\\Get-PsaRouteStatus -Region Ea^Typo # suffix", "EaTypo", "'East Lab'", CompletionKind.ParameterValue)]
    [InlineData(RuntimeImport, "$report = Get-PsaRouteSt^Typo # suffix", "Get-PsaRouteStTypo", "Get-PsaRouteStatus", CompletionKind.Command)]
    [InlineData(UsingManifest, "$report = @(Network\\Get-PsaRouteStatus -Re^Typo)", "-ReTypo", "-Region", CompletionKind.ParameterName)]
    [InlineData(UsingManifest, "$report = (Network\\Get-PsaRouteStatus -Region Ea^Typo)", "EaTypo", "'East Lab'", CompletionKind.ParameterValue)]
    [InlineData(UsingManifest, "$report = $(Network\\Get-PsaRouteStatus -Region Ea^Typo)", "EaTypo", "'East Lab'", CompletionKind.ParameterValue)]
    [InlineData(RuntimeImport, "$report = Get-PsaRouteStatus -Ro^Typo | Out-String", "-RoTypo", "-RouteId", CompletionKind.ParameterName)]
    public async Task OffersModuleMembersAtTheWholeTokenWithoutImporting(string import, string command, string replaced, string expected,
        CompletionKind kind)
    {
        using var fixture = new Files();
        await using var session = new PowerShellSession("workspace-module-completion");
        var request = fixture.Request(import + command);
        var rows = await session.CompleteEditorAsync(request, Token);
        var result = Assert.Single(rows, row => row.CompletionText == expected);
        Assert.Equal(kind, result.Kind);
        Assert.Equal(request.Caller.Text.LastIndexOf(replaced, StringComparison.Ordinal), result.ReplacementIndex);
        Assert.Equal(replaced.Length, result.ReplacementLength);
        Assert.Contains("Route.psm1", result.ToolTip);
        Assert.Empty(session.NativeRunspace.SessionStateProxy.InvokeCommand.GetCommands(
            "Get-PsaRouteStatus", CommandTypes.Function, nameIsPattern: false));
    }

    [Fact]
    public async Task UsesTheOrdinaryFunctionBodysOwnImportAndNoRuntimeCaller()
    {
        using var fixture = new Files();
        await using var session = new PowerShellSession("workspace-module-local-scope");
        var request = fixture.Request("function Invoke-Report {\n" + RuntimeImport + "Get-PsaRouteStatus -Ro^\n}");
        Assert.Contains(await session.CompleteEditorAsync(request, Token), row => row.CompletionText == "-RouteId");
        var unrelated = fixture.Request(RuntimeImport + "function Invoke-Report {\nGet-PsaRouteStatus -Ro^\n}");
        Assert.DoesNotContain(await session.CompleteEditorAsync(unrelated, Token), row => row.CompletionText == "-RouteId");
    }

    [Theory]
    [InlineData("begin {\n" + RuntimeImport + "Get-PsaRouteSt^Typo\n}", "Get-PsaRouteStatus")]
    [InlineData("begin {\n" + RuntimeImport + "} process {\n$_ | Get-PsaRouteStatus -Ro^Typo\n}", "-RouteId")]
    [InlineData("function Invoke-Report { begin {\n" + RuntimeImport +
        "} process {\nGet-PsaRouteStatus -Region Ea^Typo\n} }", "'East Lab'")]
    [InlineData(UsingManifest + "begin { $tag = 'lab' } process { $_ } end {\nNetwork\\Get-PsaRouteSt^Typo\n}",
        "Network\\Get-PsaRouteStatus")]
    [InlineData("begin {\n" + RuntimeImport + "} process { $_ } end {\nGet-PsaRouteStatus -Ro^Typo\n}", "-RouteId")]
    [InlineData("begin {\n" + RuntimeImport + "} process {\n$report = @(Get-PsaRouteStatus -Ro^Typo)\n}", "-RouteId")]
    public async Task CompletesLocalExportsAcrossGuaranteedPipelinePhases(string source, string expected)
    {
        using var fixture = new Files();
        await using var session = new PowerShellSession("workspace-module-pipeline");
        var rows = await session.CompleteEditorAsync(fixture.Request(source), Token);
        Assert.Contains(rows, row => row.CompletionText == expected && row.ToolTip.Contains("Route.psm1", StringComparison.Ordinal));
        Assert.Empty(session.NativeRunspace.SessionStateProxy.InvokeCommand.GetCommands(
            "Get-PsaRouteStatus", CommandTypes.Function, nameIsPattern: false));
    }

    [Theory]
    [InlineData("process {\n" + RuntimeImport + "} end {\nGet-PsaRouteSta^tus\n}")]
    [InlineData("begin { if ($true) {\n" + RuntimeImport + "} } process {\nGet-PsaRouteSta^tus\n}")]
    [InlineData("begin {\n" + RuntimeImport + "} process {\nGet-PsaRouteSta^tus\nfunction Get-PsaRouteStatus {}\n}")]
    [InlineData("begin {\n" + RuntimeImport + "} process {\nGet-PsaRouteSta^tus | Set-Alias Get-PsaRouteStatus Write-Output\n}")]
    [InlineData("begin {\n" + RuntimeImport + "} process { & $setup } end {\nGet-PsaRouteSta^tus\n}")]
    [InlineData("begin {\n" + RuntimeImport + "} clean {\nGet-PsaRouteSta^tus\n}")]
    [InlineData(RuntimeImport + "$report = @(Set-Alias Get-PsaRouteStatus Write-Output; Get-PsaRouteSta^tus)")]
    [InlineData(RuntimeImport + "$report = & { Get-PsaRouteSta^tus }")]
    [InlineData(RuntimeImport + "$report = Get-PsaRouteSta^tus > out.txt")]
    [InlineData(RuntimeImport + "$report = Get-PsaRouteSta^tus | Set-Alias Get-PsaRouteStatus Write-Output")]
    [InlineData(RuntimeImport + "if (Get-PsaRouteSta^tus) { 'ok' }")]
    public async Task DeclinesUncertainExportsAcrossPipelinePhases(string source)
    {
        using var fixture = new Files();
        await using var session = new PowerShellSession("workspace-module-pipeline-guards");
        var request = fixture.Request(source);
        Assert.DoesNotContain(await session.CompleteEditorAsync(request, Token),
            row => row.CompletionText == "Get-PsaRouteStatus");
        Assert.Null(await session.GetWorkspaceModuleDefinitionAsync(request, Token));
    }

    [Fact]
    public async Task RetainsNativeMemberCompletionForAClassIntroducedByUsingModule()
    {
        using var fixture = new Files();
        await File.WriteAllTextAsync(fixture.ModulePath, "class PsaLocalDispatch { [string] $Location }", Token);
        var relative = Path.GetRelativePath(Environment.CurrentDirectory, fixture.ModulePath).Replace('\\', '/');
        if (!relative.StartsWith(".", StringComparison.Ordinal)) relative = "./" + relative;
        await using var session = new PowerShellSession("workspace-module-native-type");
        var request = fixture.Request($"using module '{relative}'\n[PsaLocalDispatch]::new().Loc^");
        var baseline = await session.CompleteAsync(request.Caller.Text, request.CaretOffset, Token);
        Assert.Contains(baseline, row => row.CompletionText == "Location");
        Assert.Equal(baseline, await session.CompleteEditorAsync(request, Token));
    }

    [Fact]
    public async Task ManifestIntersectsExplicitModuleExportsAndDraftsAreAuthoritative()
    {
        using var fixture = new Files();
        await using var session = new PowerShellSession("workspace-export-visibility");
        var visible = await session.CompleteEditorAsync(fixture.Request(UsingManifest + "Get-PsaRoute^"), Token);
        Assert.Equal(["Get-PsaRouteStatus"], visible.Where(item => item.Kind == CompletionKind.Command).Select(item => item.CompletionText));
        var direct = await session.CompleteEditorAsync(fixture.Request(RuntimeImport + "Get-PsaRoute^"), Token);
        Assert.Contains(direct, row => row.CompletionText == "Get-PsaRouteHiddenByManifest");
        Assert.DoesNotContain(direct, row => row.CompletionText == "Get-PsaRoutePrivate");

        var manifestDraft = Manifest.Replace("Get-PsaRouteStatus", "Get-PsaRouteHiddenByManifest", StringComparison.Ordinal);
        var draft = new WorkspaceScriptSnapshot(fixture.ManifestPath, manifestDraft, 5);
        var changed = await session.CompleteEditorAsync(fixture.Request(UsingManifest + "Get-PsaRoute^", draft), Token);
        Assert.Equal(["Get-PsaRouteHiddenByManifest"], changed.Where(item => item.Kind == CompletionKind.Command).Select(item => item.CompletionText));
        var moduleDraft = new WorkspaceScriptSnapshot(fixture.ModulePath,
            "function Get-PsaRouteStatus { param($RestoredDraftRegion) }", 7);
        var draftRows = await session.CompleteEditorAsync(fixture.Request(UsingManifest + "Get-PsaRouteStatus -Rest^", moduleDraft), Token);
        Assert.Contains(draftRows, item => item.CompletionText == "-RestoredDraftRegion");
    }

    [Theory]
    [InlineData("Import-Module \"$PSScriptRoot/Route.psm1\" -Prefix test\n")]
    [InlineData("Import-Module \"$PSScriptRoot/../Route.psm1\"\n")]
    [InlineData("if ($true) { Import-Module \"$PSScriptRoot/Route.psm1\" }\n")]
    [InlineData("function Import-Module { }\n" + RuntimeImport)]
    [InlineData("Get-Date\n" + RuntimeImport)]
    [InlineData(UsingManifest + "Set-Alias Get-PsaRouteStatus Get-Date\n")]
    public async Task DoesNotSpeculateAboutImportsWithUnprovenLocationOrBindings(string import)
    {
        using var fixture = new Files();
        await using var session = new PowerShellSession("workspace-module-guards");
        Assert.DoesNotContain(await session.CompleteEditorAsync(fixture.Request(import + "Get-PsaRouteSt^"), Token),
            row => row.CompletionText == "Get-PsaRouteStatus");
    }

    [Fact]
    public async Task DeclinesDependencyLoadAndDoesNotReplaceAnInvalidOpenModuleWithItsDiskVersion()
    {
        using var fixture = new Files();
        await using var session = new PowerShellSession("workspace-module-unproven-manifest");
        var dependantManifest = new WorkspaceScriptSnapshot(fixture.ManifestPath, Manifest.Replace("RootModule",
            "RequiredModules = @('UnprovenModule')\n  RootModule", StringComparison.Ordinal), 3);
        var request = fixture.Request(UsingManifest + "Get-PsaRouteSt^", dependantManifest);
        Assert.DoesNotContain(await session.CompleteEditorAsync(request, Token), row => row.CompletionText == "Get-PsaRouteStatus");
        var invalid = new WorkspaceScriptSnapshot(fixture.ModulePath, "function Get-PsaRouteStatus {", 4);
        request = fixture.Request(UsingManifest + "Get-PsaRouteSt^", invalid);
        Assert.DoesNotContain(await session.CompleteEditorAsync(request, Token), row => row.CompletionText == "Get-PsaRouteStatus");
    }

    [Fact]
    public async Task ResolvesLeadingParentStepsWithinTheWorkspaceButNotBeyondIt()
    {
        using var fixture = new Files();
        await using var session = new PowerShellSession("workspace-module-parent-path");
        var caller = Directory.CreateDirectory(Path.Combine(fixture.Root, "tools")).FullName;
        var path = Path.Combine(caller, "Caller.ps1");
        await File.WriteAllTextAsync(path, "# On disk", Token);
        var request = fixture.Request("using module '../Network.psd1'\nGet-PsaRouteSt^");
        request = request with { Caller = request.Caller with { SourcePath = path } };
        Assert.Contains(await session.CompleteEditorAsync(request, Token), row => row.CompletionText == "Get-PsaRouteStatus");
        var outside = request with { WorkspaceRoot = caller };
        Assert.DoesNotContain(await session.CompleteEditorAsync(outside, Token), row => row.CompletionText == "Get-PsaRouteStatus");
    }

    [Fact]
    public async Task ManifestCandidatesMatchTheCommandsPowerShellActuallyImports()
    {
        using var fixture = new Files();
        await using var session = new PowerShellSession("workspace-module-native-exports");
        var request = fixture.Request(UsingManifest + "Network\\^");
        var before = await session.CompleteEditorAsync(request, Token);
        var expected = new[] { "Network\\Get-PsaRouteStatus", "Network\\gpRoute" };
        Assert.Equal(expected, before.Where(item => item.ToolTip.Contains("Route.psm1", StringComparison.Ordinal))
            .Select(item => item.CompletionText).Order(StringComparer.OrdinalIgnoreCase));
        var manifest = fixture.ManifestPath.Replace("'", "''", StringComparison.Ordinal);
        var events = await session.ExecuteAsync(new ExecutionRequest($"Import-Module -Name '{manifest}'"), Token);
        await foreach (var item in events.ReadAllAsync(Token))
            Assert.IsNotType<ErrorReceivedEvent>(item);
        var discovery = session.NativeRunspace.SessionStateProxy.InvokeCommand;
        Assert.All(expected, name => Assert.Single(discovery.GetCommands(name, CommandTypes.Function | CommandTypes.Alias, false)));
        Assert.Empty(discovery.GetCommands("Network\\Get-PsaRouteHiddenByManifest", CommandTypes.Function, false));
    }

    [Fact]
    public async Task LiveBindingsWinAndPassiveUsingDoesNotRunAnUnprovenModule()
    {
        using var fixture = new Files();
        await using var session = new PowerShellSession("workspace-module-live");
        var events = await session.ExecuteAsync(new ExecutionRequest("function Get-PsaRouteStatus { param($RuntimeRegion) }"), Token);
        await foreach (var item in events.ReadAllAsync(Token))
        {
            Assert.IsNotType<ErrorReceivedEvent>(item);
        }
        var live = await session.CompleteEditorAsync(fixture.Request(UsingManifest + "Get-PsaRouteStatus -R^"), Token);
        Assert.Contains(live, row => row.CompletionText == "-RuntimeRegion");
        Assert.DoesNotContain(live, row => row.CompletionText == "-Region");

        var marker = Path.Combine(fixture.Root, "executed").Replace("'", "''", StringComparison.Ordinal);
        await File.WriteAllTextAsync(fixture.ModulePath,
            $"[IO.File]::WriteAllText('{marker}', 'imported')\n" + Definition, Token);
        var result = await session.CompleteEditorAsync(fixture.Request("using module './Route.psm1'\nGet-PsaRouteHi^"), Token);
        Assert.DoesNotContain(result, row => row.CompletionText == "Get-PsaRouteHiddenByManifest");
        Assert.False(File.Exists(marker));
    }

    internal sealed class Files : IDisposable
    {
        private readonly DirectoryInfo _root;
        internal string Root => _root.FullName;
        internal string CallerPath => Path.Combine(Root, "Caller.ps1");
        internal string ModulePath => Path.Combine(Root, "Route.psm1");
        internal string ManifestPath => Path.Combine(Root, "Network.psd1");

        public Files(string pathSuffix = "")
        {
            _root = Directory.CreateDirectory(Path.Combine(TestPaths.FindRepoRoot(), "Agentworking",
                $"module-intellisense-{Guid.NewGuid():N}{pathSuffix}"));
            File.WriteAllText(CallerPath, "# On disk");
            File.WriteAllText(ModulePath, Definition);
            File.WriteAllText(ManifestPath, Manifest);
        }

        public WorkspaceCompletionRequest Request(string marked, params WorkspaceScriptSnapshot[] buffers) =>
            new(Root, new(CallerPath, marked.Replace("^", string.Empty, StringComparison.Ordinal), 1), marked.IndexOf('^'), buffers);

        public void Dispose() => _root.Delete(recursive: true);
    }
}
