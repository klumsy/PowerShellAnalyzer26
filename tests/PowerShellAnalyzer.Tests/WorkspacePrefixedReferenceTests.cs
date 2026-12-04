using System.Management.Automation;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Application.Services;
using PowerShellAnalyzer.Infrastructure;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class WorkspacePrefixedReferenceTests
{
    private const string Function = "Get-PsaRouteStatus";
    private const string Import = "Import-Module -Name \"$PSScriptRoot/Network.psd1\" -Prefix 'Lab'\n";
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ReferencesFromAliasAndDeclarationAgreeAcrossImportFormsAndRejectLookalikes()
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        var manifest = await File.ReadAllTextAsync(files.ManifestPath, Token);
        await File.WriteAllTextAsync(files.ManifestPath, manifest.Replace("ModuleVersion", "DefaultCommandPrefix = 'Coast'\nModuleVersion",
            StringComparison.Ordinal), Token);
        var declaration = new WorkspaceSource(files.ModulePath, "Route.psm1", await File.ReadAllTextAsync(files.ModulePath, Token), null);
        var qualified = await WriteAsync(files, "Day.ps1", Import + "Network\\Get-LabPsaRouteStatus -Region 'East Lab'");
        var alias = await WriteAsync(files, "Night.ps1", "function Invoke-NightSurvey {\n" + Import + "$value = (LabgpRoute -Region 'West')\n}");
        var inherits = await WriteAsync(files, "Coastal.ps1", "using module './Network.psd1'\nGet-CoastPsaRouteStatus -Region 'West'");
        var noPrefix = await WriteAsync(files, "Direct.ps1", "Import-Module \"$PSScriptRoot/Route.psm1\"\ngpRoute -Region 'West'");
        var qualifiedAlias = await WriteAsync(files, "NotACall.ps1", Import + "Network\\LabgpRoute -Region 'West'");
        var dynamicPrefix = await WriteAsync(files, "Dynamic.ps1", Import.Replace("'Lab'", "$lab", StringComparison.Ordinal) + "LabgpRoute");
        var shadow = await WriteAsync(files, "Unrelated.ps1", Import + "function LabgpRoute { 'local' }\nLabgpRoute");
        var other = await WriteAsync(files, "Other.psm1", "function Get-PsaRouteStatus { 'other declaration' }");
        var differentModule = await WriteAsync(files, "OtherCaller.ps1", Import.Replace("Network.psd1", "Other.psm1", StringComparison.Ordinal) +
            "Get-LabPsaRouteStatus");
        var sources = new WorkspaceSources([declaration, qualified, alias, inherits, noPrefix, qualifiedAlias, dynamicPrefix, shadow, other, differentModule], 0, false);
        await using var session = new PowerShellSession("prefixed-workspace-references");

        var aliasOrigin = new WorkspaceReferenceRequest(files.Root, alias, alias.Text.IndexOf("LabgpRoute", StringComparison.Ordinal) + 5, sources, []);
        var declarationOrigin = aliasOrigin with { Origin = declaration, Caret = declaration.Text.IndexOf(Function, StringComparison.Ordinal) + 5 };
        foreach (var request in new[] { aliasOrigin, declarationOrigin })
        {
            var result = Assert.IsType<WorkspaceReferences>(await session.FindWorkspaceReferencesAsync(request, Token));
            Assert.True(result.IsModuleExport);
            Assert.Equal(Function, result.Name);
            Assert.Equal(0, result.UnresolvedCalls);
            Assert.False(result.LimitReached);
            Assert.Equal([declaration, qualified, alias, inherits, noPrefix], result.Entries.Select(entry => entry.Source));
            Assert.Equal(["Declaration", "Prefixed call", "Prefixed alias", "Prefixed call", "Module alias"], result.Entries.Select(entry => entry.Kind));
            Assert.Equal([Function, "Network\\Get-LabPsaRouteStatus", "LabgpRoute", "Get-CoastPsaRouteStatus", "gpRoute"],
                result.Entries.Select(entry => entry.Source.Text.Substring(entry.Offset, entry.Length)));
        }

        var graph = Assert.IsType<WorkspaceCallHierarchy>(await session.GetWorkspaceCallHierarchyAsync(aliasOrigin, Token));
        Assert.Equal(Function, graph.Name);
        Assert.Same(declaration, graph.Declaration.Source);
        Assert.Equal(4, graph.Callers.SelectMany(group => group.Sites).Count());
        var wrapper = Assert.Single(graph.Callers, group => group.Name == "Invoke-NightSurvey");
        Assert.Same(alias, wrapper.Declaration?.Source);
        Assert.Equal("Prefixed alias", Assert.Single(wrapper.Sites).Kind);
        var wrapperCaret = alias.Text.IndexOf("Invoke-NightSurvey", StringComparison.Ordinal);
        var outgoing = Assert.IsType<WorkspaceCallHierarchy>(await session.GetWorkspaceCallHierarchyAsync(
            aliasOrigin with { Caret = wrapperCaret }, Token));
        var callee = Assert.Single(outgoing.Callees);
        Assert.Same(declaration, callee.Declaration?.Source);
        Assert.Equal("Prefixed alias", Assert.Single(callee.Sites).Kind);
        Assert.Equal(0, graph.UnboundIncoming);
        Assert.Empty(session.NativeRunspace.SessionStateProxy.InvokeCommand.GetCommands("LabgpRoute", CommandTypes.Alias, nameIsPattern: false));

        var prefixSite = Assert.Single(graph.Callers.SelectMany(group => group.Sites), call => call.Source == inherits);
        Assert.True(await prefixSite.Witness!.IsCurrentAsync(Token));
        await File.WriteAllTextAsync(files.ManifestPath, manifest, Token);
        Assert.False(await prefixSite.Witness.IsCurrentAsync(Token));
        var after = Assert.IsType<WorkspaceReferences>(await session.FindWorkspaceReferencesAsync(aliasOrigin, Token));
        Assert.DoesNotContain(after.Entries, entry => entry.Source == inherits);
        Assert.Contains(after.Entries, entry => entry.Source == qualified);
    }

    [Fact]
    public async Task SourceRenameRefusesAPrefixedHelperExportWhenItsModuleRootIsOutsideTheCatalog()
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        var declaration = await WriteAsync(files, "Definition.ps1", $"function {Function} {{ 'ready' }}");
        await File.WriteAllTextAsync(files.ModulePath, ". \"$PSScriptRoot/Definition.ps1\"\nExport-ModuleMember -Function " + Function, Token);
        var caller = await WriteAsync(files, "Caller.ps1", Import + "Get-LabPsaRouteStatus");
        var catalog = new WorkspaceSources([declaration, caller], 0, false);
        await using var session = new PowerShellSession("prefixed-export-rename-guard");
        foreach (var source in catalog.Entries)
        {
            var request = new WorkspaceReferenceRequest(files.Root, source, source.Text.LastIndexOf("RouteStatus", StringComparison.Ordinal), catalog, []);
            var references = Assert.IsType<WorkspaceReferences>(await session.FindWorkspaceReferencesAsync(request, Token));
            Assert.True(references.IsModuleExport);
            Assert.Equal([declaration, caller], references.Entries.Select(entry => entry.Source));
            var rename = await session.AnalyzeWorkspaceRenameAsync(request, "Get-PsaNewRouteStatus", Token);
            Assert.Null(rename.References);
            Assert.Contains("source catalog is incomplete", rename.Message, StringComparison.Ordinal);
        }
        Assert.Equal(declaration.Text, await File.ReadAllTextAsync(declaration.Path!, Token));
        Assert.Equal(caller.Text, await File.ReadAllTextAsync(caller.Path!, Token));
    }

    [Fact]
    public async Task ShippedDemosLinkDifferentPrefixesThroughTheWorkspaceCatalog()
    {
        var root = Path.Combine(TestPaths.FindRepoRoot(), "scripts");
        var index = new WorkspaceSymbolIndex(new WorkspaceFileDiscovery(), new WorkspaceTextSearch(), new WorkspaceSymbolParser());
        var catalog = await index.ReadSourcesAsync(root, [], Token);
        var origin = Assert.Single(catalog.Entries, source => source.DisplayPath == "66zb-Prefixed-Module-References-Demo.ps1");
        var references = new WorkspaceReferenceRequest(root, origin, origin.Text.LastIndexOf("Get-FieldPSASignalReading", StringComparison.Ordinal), catalog, []);
        await using var session = new PowerShellSession("prefixed-workspace-demo-catalog", objectInspection: null, preloadBundledManagement: true);
        Assert.Contains(catalog.Entries, entry => Path.GetFileName(entry.Path) == "Get-PSASignalReading.ps1");
        var definition = await session.GetWorkspaceModuleDefinitionAsync(new(root, new(origin.Path!, origin.Text, 0), references.Caret, []), Token);
        Assert.NotNull(definition);
        var result = Assert.IsType<WorkspaceReferences>(await session.FindWorkspaceReferencesAsync(references, Token));
        Assert.Equal("Get-PSASignalReading", result.Name);
        Assert.Equal("Get-PSASignalReading.ps1", Path.GetFileName(result.Entries[0].Source.Path));
        Assert.Contains(result.Entries, site => site.Source == origin && site.Kind == "Prefixed call");
        Assert.Contains(result.Entries, site => site.Source.DisplayPath == "66za-Prefixed-Module-IntelliSense-Demo.ps1" &&
            site.Kind == "Prefixed alias" && site.Source.Text.Substring(site.Offset, site.Length) == "Get-LabPSASignal");
    }

    private static async Task<WorkspaceSource> WriteAsync(WorkspaceModuleCompletionTests.Files files, string name, string text)
    {
        var path = Path.Combine(files.Root, name);
        await File.WriteAllTextAsync(path, text, Token);
        return new(path, name, text, null);
    }
}
