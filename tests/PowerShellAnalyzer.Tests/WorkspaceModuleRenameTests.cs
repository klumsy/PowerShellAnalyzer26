using System.Management.Automation;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Application.Services;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class WorkspaceModuleRenameTests
{
    internal const string Old = "Get-PsaSignal";
    internal const string New = "Read-PsaSignal";
    internal const string Import = "Import-Module \"$PSScriptRoot/Relay.psd1\"";
    internal const string Module = "function Get-PsaSignal { 'ready' }\r\nSet-Alias Signal 'Get-PsaSignal'\r\n" +
        "Export-ModuleMember -Function 'Get-PsaSignal' -Alias Signal\r\n";
    internal const string Manifest = "@{ RootModule = 'Relay.psm1'; ModuleVersion = '1.0'; " +
        "FunctionsToExport = @('Get-PsaSignal'); AliasesToExport = 'Signal'; Description = 'Get-PsaSignal' }\n";
    internal const string Caller = Import + "\nRelay\\GET-PSASIGNAL\nSignal\n'Get-PsaSignal'\n";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReviewsLiteralExportsQualifiedCallsPrefixesAndAliasTargetsWithoutExecuting(bool fromPrefix)
    {
        using var files = Files.Create();
        var module = await files.WriteAsync("Relay.psm1", Module);
        var manifest = await files.WriteAsync("Relay.psd1", Manifest);
        var caller = await files.WriteAsync("Report.ps1", Caller);
        var prefix = await files.WriteAsync("Flight.ps1", Import + " -Prefix Flight\nGet-FlightPsaSignal\nFlightSignal\n");
        var origin = fromPrefix ? prefix : module;
        var request = files.Request(origin, fromPrefix ? "Get-FlightPsaSignal" : Old);
        await using var session = new PowerShellSession("module-rename");
        var result = await session.AnalyzeWorkspaceRenameAsync(request, New, Token);
        Assert.True(result.References is not null, result.Message);
        var matches = result.References!;
        Assert.True(matches.IsModuleExport);
        Assert.Equal(6, matches.Entries.Count);
        Assert.Equal(Module.Replace(Old, New, StringComparison.Ordinal), Project(module));
        Assert.Equal(Manifest.Replace("@('Get-PsaSignal')", "@('Read-PsaSignal')", StringComparison.Ordinal), Project(manifest));
        Assert.Equal(Caller.Replace("GET-PSASIGNAL", New, StringComparison.Ordinal), Project(caller));
        Assert.Equal(prefix.Text.Replace("Get-FlightPsaSignal", "Read-FlightPsaSignal", StringComparison.Ordinal), Project(prefix));
        Assert.Empty(session.NativeRunspace.SessionStateProxy.InvokeCommand.GetCommands(Old, CommandTypes.Function, false));
        Assert.Empty(session.NativeRunspace.SessionStateProxy.InvokeCommand.GetCommands(New, CommandTypes.Function, false));

        // Native PowerShell confirms that the post-edit import exposes both spellings of each alias as intended.
        foreach (var source in new[] { module, manifest, caller, prefix })
            await File.WriteAllTextAsync(source.Path!, Project(source), Token);
        using var shell = System.Management.Automation.PowerShell.Create(RunspaceMode.NewRunspace);
        shell.AddCommand(caller.Path!);
        Assert.Equal(["ready", "ready", Old], shell.Invoke().Select(item => item.BaseObject));
        Assert.False(shell.HadErrors);
        using var prefixedShell = System.Management.Automation.PowerShell.Create(RunspaceMode.NewRunspace);
        prefixedShell.AddCommand(prefix.Path!);
        Assert.Equal(["ready", "ready"], prefixedShell.Invoke().Select(item => item.BaseObject));
        Assert.False(prefixedShell.HadErrors);

        string Project(WorkspaceSource source) => Assert.IsType<WorkspaceReplacement.Change>(WorkspaceReplacement.ComposeRename(
            source, matches.Entries.Where(site => site.Source == source).ToArray(), Old, New, Token)).Updated;
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task RenamesHelperDeclarationAndLiteralModuleMetadata(bool folderLoader, bool fromCaller)
    {
        using var files = Files.Create();
        Directory.CreateDirectory(Path.Combine(files.Root, "Public"));
        var definition = await files.WriteAsync("Public/Signal.ps1", "function Get-PsaSignal { 'ready' }\r\nSet-Alias Signal 'Get-PsaSignal'\r\n");
        var module = await files.WriteAsync("Relay.psm1", (folderLoader
            ? "Get-ChildItem -LiteralPath \"$PSScriptRoot/Public\" -Filter '*.ps1' -File | ForEach-Object { . $_.FullName }\n"
            : ". (Join-Path $PSScriptRoot 'Public/Signal.ps1')\n") +
            "Export-ModuleMember -Function 'Get-PsaSignal' -Alias Signal\n");
        var manifest = await files.WriteAsync("Relay.psd1", Manifest);
        var caller = await files.WriteAsync("Flight.ps1", Import + " -Prefix Flight\nRelay\\Get-FlightPsaSignal\nFlightSignal\n'Get-PsaSignal'\n");
        var request = fromCaller ? files.Request(caller, "Get-FlightPsaSignal") : files.Request(definition, Old);
        await using var session = new PowerShellSession("helper-module-rename", objectInspection: null, preloadBundledManagement: true);
        var result = await session.AnalyzeWorkspaceRenameAsync(request, New, Token);
        Assert.True(result.References is not null, result.Message);
        var references = result.References!;
        Assert.True(references.IsModuleExport);
        Assert.Equal(5, references.Entries.Count);
        Assert.Collection(references.Entries.Where(edit => edit.Source == definition),
            declaration => Assert.True(declaration.IsDeclaration), alias => Assert.Equal("Alias target", alias.Kind));
        Assert.DoesNotContain(references.Entries, entry => entry.Source == caller && entry.Preview == "FlightSignal");
        Assert.Empty(session.NativeRunspace.SessionStateProxy.InvokeCommand.GetCommands(New, CommandTypes.Function, false));

        var changes = new[] { definition, module, manifest, caller }.ToDictionary(source => source,
            source => Assert.IsType<WorkspaceReplacement.Change>(WorkspaceReplacement.ComposeRename(source,
                references.Entries.Where(site => site.Source == source).ToArray(), Old, New, Token)).Updated);
        Assert.Contains("Set-Alias Signal 'Read-PsaSignal'", changes[definition], StringComparison.Ordinal);
        Assert.Contains("Relay\\Read-FlightPsaSignal\nFlightSignal\n'Get-PsaSignal'", changes[caller], StringComparison.Ordinal);
        Assert.Contains("Description = 'Get-PsaSignal'", changes[manifest], StringComparison.Ordinal);
        Assert.Equal(module.Text, await File.ReadAllTextAsync(module.Path!, Token));
        foreach (var (source, updated) in changes)
            await File.WriteAllTextAsync(source.Path!, updated, Token);
        using var native = System.Management.Automation.PowerShell.Create(RunspaceMode.NewRunspace);
        native.AddCommand(caller.Path!);
        Assert.Equal(["ready", "ready", Old], native.Invoke().Select(item => item.BaseObject));
        Assert.False(native.HadErrors);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SharedHelperBlocksRenameEvenIfItsOtherModuleHasNoCallers(bool withOtherCaller)
    {
        using var files = Files.Create();
        Directory.CreateDirectory(Path.Combine(files.Root, "Public"));
        const string loader = ". \"$PSScriptRoot/Public/Signal.ps1\"\n";
        var helper = await files.WriteAsync("Public/Signal.ps1", "function Get-PsaSignal { 'ready' }\n");
        await files.WriteAsync("Relay.psm1", loader);
        await files.WriteAsync("Relay.psd1", Manifest);
        await files.WriteAsync("Other.psm1", loader);
        await files.WriteAsync("Report.ps1", Import + "\nRelay\\Get-PsaSignal\n");
        if (withOtherCaller)
            await files.WriteAsync("Inventory.ps1", "Import-Module \"$PSScriptRoot/Other.psm1\"\nOther\\Get-PsaSignal\n");
        await using var session = new PowerShellSession("shared-helper-rename", objectInspection: null, preloadBundledManagement: true);
        var result = await session.AnalyzeWorkspaceRenameAsync(files.Request(helper, Old), New, Token);
        Assert.Null(result.References);
        Assert.Contains(withOtherCaller ? "shared" : "Other.psm1", result.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task FileNameDrivenExportResolvesButDoesNotOfferAnIncompleteSymbolRename()
    {
        using var files = Files.Create();
        Directory.CreateDirectory(Path.Combine(files.Root, "Public"));
        var helper = await files.WriteAsync("Public/Get-PsaSignal.ps1", "function Get-PsaSignal { 'ready' }\n");
        await files.WriteAsync("Relay.psm1", """
            $public = @(Get-ChildItem -LiteralPath "$PSScriptRoot/Public" -Filter '*.ps1' -File)
            foreach ($part in $public) { . $part.FullName }
            Export-ModuleMember -Function $public.BaseName
            """);
        await files.WriteAsync("Report.ps1", "Import-Module \"$PSScriptRoot/Relay.psm1\"\nRelay\\Get-PsaSignal\n");
        await using var session = new PowerShellSession("generated-helper-rename", objectInspection: null, preloadBundledManagement: true);
        var request = files.Request(helper, Old);
        var references = await session.FindWorkspaceReferencesAsync(request, Token);
        Assert.True(references?.IsModuleExport);
        var result = await session.AnalyzeWorkspaceRenameAsync(request, New, Token);
        Assert.Null(result.References);
        Assert.Contains("generated", result.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("Export-ModuleMember -Function Get-* -Alias Signal", "changing module export")]
    [InlineData("Get-Command 'Get-PsaSignal'", "indirect invocation")]
    [InlineData("Get-Command 'Get-Psa*'", "indirect invocation")]
    [InlineData("$cmd = 'Get-PsaSignal'; & $cmd", "indirect invocation")]
    [InlineData("Read-FlightPsaSignal", "already uses")]
    [InlineData("Import-Module \"$PSScriptRoot/Relay.psd1\" -Function Get-PsaSignal", "indirect invocation")]
    public async Task RejectsPotentiallyBreakingEdits(string extra, string reason)
    {
        using var files = Files.Create();
        var module = await files.WriteAsync("Relay.psm1", extra.StartsWith("Export-ModuleMember", StringComparison.Ordinal)
            ? Module[..Module.IndexOf("Export-ModuleMember", StringComparison.Ordinal)] + extra : Module);
        await files.WriteAsync("Relay.psd1", Manifest);
        await files.WriteAsync("Report.ps1", Caller);
        await files.WriteAsync("Flight.ps1", Import + " -Prefix Flight\nGet-FlightPsaSignal\n");
        if (!extra.StartsWith("Export-ModuleMember", StringComparison.Ordinal)) await files.WriteAsync("Other.ps1", extra);
        await using var session = new PowerShellSession("module-rename-refusal");
        var result = await session.AnalyzeWorkspaceRenameAsync(files.Request(module, Old), New, Token);
        Assert.Null(result.References);
        Assert.Contains(reason, result.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task PackagedExampleKeepsItsModuleQualifierAndPrefixFromTheCallSite()
    {
        var demo = Path.Combine(TestPaths.FindRepoRoot(), "scripts", "ModuleRenameDemo");
        using var files = Files.Create();
        Directory.CreateDirectory(Path.Combine(files.Root, "Public"));
        foreach (var name in new[] { "RelayHealth.psm1", "RelayHealth.psd1", "Public/RelayHealth.ps1" })
            await files.WriteAsync(name, await File.ReadAllTextAsync(Path.Combine(demo, name), Token));
        var caller = await files.WriteAsync("Report.ps1", await File.ReadAllTextAsync(Path.Combine(demo, "Report.ps1"), Token));
        var request = files.Request(caller, "RelayHealth\\Get-FieldPSARelayHealth");
        await using var session = new PowerShellSession("module-rename-demo", objectInspection: null, preloadBundledManagement: true);
        var result = await session.AnalyzeWorkspaceRenameAsync(request, "Read-PSARelayHealth", Token);
        Assert.True(result.References is not null, result.Message);
        Assert.EndsWith(Path.Combine("Public", "RelayHealth.ps1"), result.References!.Entries[0].Source.Path, StringComparison.Ordinal);
        var edit = Assert.Single(result.References!.Entries, site => site.Source == caller);
        var updated = Assert.IsType<WorkspaceReplacement.Change>(WorkspaceReplacement.ComposeRename(caller, [edit],
            "Get-PSARelayHealth", "Read-PSARelayHealth", Token)).Updated;
        Assert.Contains("RelayHealth\\Read-FieldPSARelayHealth -Station 'North Ridge'", updated, StringComparison.Ordinal);
        Assert.Contains("FieldRelayHealth -Station 'South Dock'", updated, StringComparison.Ordinal);
    }

    internal sealed class Files(DirectoryInfo root) : IDisposable
    {
        private readonly List<WorkspaceSource> _sources = [];
        public string Root => root.FullName;

        public static Files Create() => new(WorkspaceReferenceTests.CreateWorkspace());

        public async Task<WorkspaceSource> WriteAsync(string name, string text)
        {
            var path = Path.GetFullPath(Path.Combine(Root, name));
            await File.WriteAllTextAsync(path, text, Token);
            var source = new WorkspaceSource(path, name, text, null);
            _sources.Add(source);
            return source;
        }

        public WorkspaceReferenceRequest Request(WorkspaceSource source, string spelling) => new(Root, source,
            source.Text.IndexOf(spelling, StringComparison.Ordinal), new(_sources, 0, false), []);

        public void Dispose() => root.Delete(recursive: true);
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;
}
