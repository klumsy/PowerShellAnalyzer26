using System.Management.Automation;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class WorkspaceModuleSourceTests
{
    internal const string ManifestImport = "using module './Network.psd1'\n";
    internal const string DirectImport = "Import-Module \"$PSScriptRoot/Route.psm1\"\n";
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private const string AdvancedModule = """
        function Get-PsaRouteStatus {
            [CmdletBinding(DefaultParameterSetName = 'ByRegion')]
            param(
                [Parameter(ParameterSetName = 'ByRegion', Position = 0)][Alias('Area')][ValidateSet('East Lab', 'West')][string] $Region,
                [Parameter(ParameterSetName = 'ById', Position = 0)][int] $RouteId
            )
            throw 'Source tools must not run this'
        }
        Set-Alias gpRoute Get-PsaRouteStatus
        Export-ModuleMember -Function Get-PsaRouteStatus -Alias gpRoute
        """;

    [Theory]
    [InlineData(ManifestImport + "Network\\Get-PsaRouteStatus -RouteId ^", "ById", "RouteId", false)]
    [InlineData(ManifestImport + "gpRoute -Area ^ # suffix", "ByRegion", "Region", true)]
    [InlineData(DirectImport + "Get-PsaRouteStatus -Region East^", "ByRegion", "Region", false)]
    [InlineData("function Invoke-Route {\n" + DirectImport + "Get-PsaRouteStatus -RouteId 12^\n}", "ById", "RouteId", true)]
    [InlineData("begin {\n" + DirectImport + "} process {\nGet-PsaRouteStatus -RouteId 12^\n}", "ById", "RouteId", false)]
    [InlineData(ManifestImport + "process { $_ } end {\nNetwork\\Get-PsaRouteStatus -Area ^\n}", "ByRegion", "Region", true)]
    [InlineData(ManifestImport + "$report = @(Network\\Get-PsaRouteStatus -RouteId 12^)", "ById", "RouteId", true)]
    [InlineData("function Invoke-Route {\n" + DirectImport + "return (Get-PsaRouteStatus -RouteId 12^)\n}", "ById", "RouteId", false)]
    public async Task SignatureShowsTheExactModuleParameterSetWithoutImport(string marked, string setName, string parameter, bool draft)
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        if (!draft) await File.WriteAllTextAsync(files.ModulePath, AdvancedModule, Token);
        var request = files.Request(marked, draft ? [new(files.ModulePath, AdvancedModule, 12)] : []);
        await using var session = new PowerShellSession("workspace-module-signature");
        var help = Assert.IsType<CommandSignatureHelp>(await session.GetEditorCommandSignatureHelpAsync(SignatureRequest(request), Token));
        Assert.Equal(draft ? CommandSignatureSource.LocalModuleDraft : CommandSignatureSource.LocalModuleDisk, help.Source);
        Assert.Equal("Get-PsaRouteStatus", help.CommandName);
        Assert.Equal(marked.Contains(DirectImport, StringComparison.Ordinal) ? "Route" : "Network", help.ModuleName);
        Assert.Equal("Route.psm1", help.SourceFileName);
        var set = Assert.Single(help.Signatures);
        Assert.Equal(setName, set.Name);
        Assert.Equal(parameter, set.ActiveParameter);
        Assert.True(await help.SourceDiskWitness!.IsCurrentAsync(Token));
        Assert.Empty(session.NativeRunspace.SessionStateProxy.InvokeCommand.GetCommands("Get-PsaRouteStatus", CommandTypes.Function, false));
    }

    [Theory]
    [InlineData("Network\\gpRo^ute", true)]
    [InlineData("Network\\Get-PsaRou^teStatus", false)]
    [InlineData("$report = @(Network\\gpRo^ute -Region 'West')", true)]
    [InlineData("$report = Network\\Get-PsaRou^teStatus -RouteId 12", false)]
    public async Task DefinitionFollowsExportAndVerifiesBothSourceDependencies(string invocation, bool draft)
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        var moduleText = "# first line\r\n\r\n" + AdvancedModule;
        await File.WriteAllTextAsync(files.ModulePath, draft ? "# existing disk version" : moduleText, Token);
        var target = new WorkspaceScriptSnapshot(files.ModulePath, moduleText, 22);
        var request = files.Request(ManifestImport + invocation, draft ? [target] : []);
        await using var session = new PowerShellSession("workspace-module-definition");
        var result = Assert.IsType<WorkspaceModuleDefinitionLocation>(await session.GetWorkspaceModuleDefinitionAsync(request, Token));
        if (draft) Assert.Same(target, result.Target);
        Assert.Equal(files.ModulePath, result.Target.SourcePath);
        Assert.Equal(moduleText, result.Target.Text);
        Assert.Equal("Network", result.ModuleName);
        Assert.Equal("Get-PsaRouteStatus", result.Name);
        Assert.Equal(moduleText.IndexOf(result.Name, StringComparison.Ordinal), result.NameOffset);
        Assert.Equal(draft, result.FromOpenDraft);
        Assert.False(result.IsLoaded);
        Assert.True(await result.DiskWitness.IsCurrentAsync(Token));
        if (draft)
            await File.AppendAllTextAsync(files.ManifestPath, "\n# changed export provenance", Token);
        else
            await File.AppendAllTextAsync(files.ModulePath, "\n# changed file", Token);
        Assert.False(await result.DiskWitness.IsCurrentAsync(Token));
    }

    [Theory]
    [InlineData(ManifestImport + "Get-PsaRoutePri^vate")]
    [InlineData(ManifestImport + "Get-PsaRouteHiddenByMani^fest")]
    [InlineData(ManifestImport + "# Get-PsaRouteSta^tus")]
    [InlineData(ManifestImport + "Write-Output 'Get-PsaRouteSta^tus'")]
    [InlineData(ManifestImport + "function Get-PsaRouteStatus {}\nGet-PsaRouteSta^tus")]
    [InlineData(ManifestImport + DirectImport + "Get-PsaRouteSta^tus")]
    [InlineData("if ($true) { " + DirectImport + "}\nGet-PsaRouteSta^tus")]
    public async Task DoesNotResolveHiddenUncertainOrNonInvocationNames(string source)
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        await using var session = new PowerShellSession("workspace-module-restrictions");
        Assert.Null(await session.GetWorkspaceModuleDefinitionAsync(files.Request(source), Token));
    }

    [Fact]
    public async Task LiveDefinitionAndSignatureTakePrecedenceOverVerifiedLocalExport()
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        var path = Path.Combine(files.Root, "Live.ps1");
        const string live = "function Get-PsaRouteStatus { param([string]$RuntimeOnly) }";
        await File.WriteAllTextAsync(path, live, Token);
        await using var session = new PowerShellSession("workspace-module-live-binding");
        await RunAsync(session, $". '{path.Replace("'", "''", StringComparison.Ordinal)}'");

        var definition = Assert.IsType<WorkspaceModuleDefinitionLocation>(await session.GetWorkspaceModuleDefinitionAsync(
            files.Request(DirectImport + "Get-PsaRouteSta^tus"), Token));
        Assert.True(definition.IsLoaded);
        Assert.Equal(path, definition.Target.SourcePath);
        var help = Assert.IsType<CommandSignatureHelp>(await session.GetEditorCommandSignatureHelpAsync(
            SignatureRequest(files.Request(ManifestImport + "Get-PsaRouteStatus -RuntimeOnly ^")), Token));
        Assert.Equal(CommandSignatureSource.Runspace, help.Source);
        Assert.Equal("RuntimeOnly", Assert.Single(help.Signatures).ActiveParameter);
    }

    [Fact]
    public async Task DetectsRunspaceImporterShadowWithoutInvokingLookupHooks()
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        await using var session = new PowerShellSession("workspace-module-native-importer");
        await RunAsync(session, "function Import-Module { throw 'Must not run' }");
        var hooks = 0;
        var intrinsics = session.NativeRunspace.SessionStateProxy.InvokeCommand;
        intrinsics.PreCommandLookupAction = (_, _) => hooks++;
        intrinsics.PostCommandLookupAction = (_, _) => hooks++;
        intrinsics.CommandNotFoundAction = (_, _) => hooks++;
        Assert.Null(await session.GetWorkspaceModuleDefinitionAsync(files.Request(DirectImport + "Get-PsaRouteSta^tus"), Token));
        Assert.Null(await session.GetEditorCommandSignatureHelpAsync(
            SignatureRequest(files.Request(DirectImport + "Get-PsaRouteStatus -Region ^")), Token));
        Assert.Equal(0, hooks);
    }

    private static WorkspaceSignatureHelpRequest SignatureRequest(WorkspaceCompletionRequest request) =>
        new(request.WorkspaceRoot, request.Caller, request.CaretOffset, request.OpenScripts);

    private static async Task RunAsync(PowerShellSession session, string text)
    {
        var events = await session.ExecuteAsync(new ExecutionRequest(text), Token);
        await foreach (var item in events.ReadAllAsync(Token))
            Assert.IsNotType<ErrorReceivedEvent>(item);
    }
}
