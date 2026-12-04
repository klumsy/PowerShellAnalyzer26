using System.Management.Automation;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;
using Psh = System.Management.Automation.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class WorkspaceModuleLiteralExportListsTests
{
    private const string Import = "using module './Network.psd1'\n";
    private const string ModuleHeader = """
        . "$PSScriptRoot/Readings.ps1"
        function Get-PsaRouteInternal { 'internal' }
        function Get-PsaRouteSchedule { 'schedule' }
        Set-Alias gpsaRoute Get-PsaRouteStatus
        """ + "\n";
    private const string Helper = """
        $script:CoreExports = @('Get-PsaRouteStatus')
        function Get-PsaRouteStatus {
            param([ValidateSet('North Lab','South Landing')][string]$Station)
            $Station
        }
        """;
    private const string Manifest = """
        @{
            RootModule = 'Route.psm1'
            ModuleVersion = '1.0'
            FunctionsToExport = @('Get-PsaRouteStatus', 'Get-PsaRouteSchedule')
            AliasesToExport = @('gpsaRoute')
        }
        """;
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("$extras = 'Get-PsaRouteSchedule', 'Get-PsaRouteInternal'\n$publish = $script:CoreExports + $extras\nExport-ModuleMember -Function $publish -Alias $aliases")]
    [InlineData("Export-ModuleMember -Function @($script:CoreExports; 'Get-PsaRouteSchedule'; 'Get-PsaRouteInternal') -Alias $aliases")]
    [InlineData("Export-ModuleMember -Function ($script:CoreExports + 'Get-PsaRouteSchedule') -Alias $aliases")]
    [InlineData("$publish = $script:CoreExports + 'Get-PsaRouteSchedule'\n$publish | Export-ModuleMember -Alias $aliases")]
    public async Task LiteralExportListsAgreeWithNativeAndKeepTheDefiningSource(string export)
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        var helper = await WriteAsync(files, "$aliases = @('gpsaRoute')\n" + export);
        await using var session = new PowerShellSession("literal-export-lists");
        var rows = (await session.CompleteEditorAsync(files.Request(Import + "Network\\^"), Token))
            .Where(item => item.ToolTip.StartsWith("Exported by Network", StringComparison.Ordinal))
            .OrderBy(item => item.CompletionText, StringComparer.OrdinalIgnoreCase).ToArray();
        Assert.Equal(["Network\\Get-PsaRouteSchedule", "Network\\Get-PsaRouteStatus", "Network\\gpsaRoute"],
            rows.Select(item => item.CompletionText));
        Assert.All(rows, item => Assert.NotNull(item.SourceDiskWitness));

        var call = files.Request(Import + "$result = @(Network\\gpsaRoute -Station No^pe)");
        var choice = Assert.Single(await session.CompleteEditorAsync(call, Token), item => item.CompletionText == "'North Lab'");
        Assert.Equal("Nope", call.Caller.Text.Substring(choice.ReplacementIndex, choice.ReplacementLength));
        var signature = Assert.IsType<CommandSignatureHelp>(await session.GetEditorCommandSignatureHelpAsync(
            new(call.WorkspaceRoot, call.Caller, call.CaretOffset, call.OpenScripts), Token));
        Assert.Equal("Readings.ps1", signature.SourceFileName);
        Assert.Equal("Station", Assert.Single(signature.Signatures).ActiveParameter);
        var jump = Assert.IsType<WorkspaceModuleDefinitionLocation>(await session.GetWorkspaceModuleDefinitionAsync(
            files.Request(Import + "$result = @(Network\\gpsa^Route -Station 'North Lab')"), Token));
        Assert.Equal(helper, jump.Target.SourcePath);
        Assert.Equal(Helper.IndexOf("Get-PsaRouteStatus {", StringComparison.Ordinal), jump.NameOffset);
        var scope = Assert.IsType<WorkspaceModuleRenameScope>(jump.RenameScope);
        Assert.Contains(scope.FunctionLists.SelectMany(list => list.Literals), literal =>
            literal.Path == helper && literal.Value == "Get-PsaRouteStatus" &&
            literal.Offset == Helper.IndexOf("'Get-PsaRouteStatus'", StringComparison.Ordinal));
        var caller = new WorkspaceSource(files.CallerPath, "Caller.ps1", call.Caller.Text, null);
        var definition = new WorkspaceSource(helper, "Readings.ps1", Helper, null);
        var use = caller.Text.IndexOf("Network\\gpsaRoute", StringComparison.Ordinal);
        var references = Assert.IsType<WorkspaceReferences>(await session.FindWorkspaceReferencesAsync(
            new(files.Root, caller, use + "Network\\".Length, new([caller, definition], 0, false), []), Token));
        Assert.Collection(references.Entries,
            row => { Assert.True(row.IsDeclaration); Assert.Same(definition, row.Source); },
            row => { Assert.Same(caller, row.Source); Assert.Equal("Network\\gpsaRoute", caller.Text.Substring(row.Offset, row.Length)); });
        Assert.True(await choice.SourceDiskWitness!.IsCurrentAsync(Token));
        Assert.Empty(session.NativeRunspace.SessionStateProxy.InvokeCommand.GetCommands("Get-PsaRouteStatus", CommandTypes.Function, false));

        using var native = Psh.Create(RunspaceMode.NewRunspace);
        var module = Assert.IsType<PSModuleInfo>(Assert.Single(native.AddCommand("Import-Module")
            .AddParameter("Name", files.ManifestPath).AddParameter("PassThru")
            .AddParameter("ErrorAction", "Stop").Invoke()).BaseObject);
        Assert.Equal(rows.Select(item => item.CompletionText),
            module.ExportedCommands.Keys.Select(name => "Network\\" + name).Order(StringComparer.OrdinalIgnoreCase));
        native.Commands.Clear();
        Assert.Equal("North Lab", Assert.Single(native.AddCommand("Network\\gpsaRoute").AddParameter("Station", "North Lab").Invoke()).BaseObject);
        Assert.False(native.HadErrors);

        await File.WriteAllTextAsync(helper, Helper.Replace("Status')", "Hidden')", StringComparison.Ordinal), Token);
        Assert.False(await choice.SourceDiskWitness.IsCurrentAsync(Token));
        Assert.False(await signature.SourceDiskWitness!.IsCurrentAsync(Token));
        Assert.False(await jump.DiskWitness.IsCurrentAsync(Token));
        Assert.Null(await session.GetWorkspaceModuleDefinitionAsync(files.Request(Import + "Network\\gpsa^Route"), Token));
    }

    [Theory]
    [InlineData("$extra = 'Get-PsaRouteSchedule'\nExport-ModuleMember -Function ($extra + @('Get-PsaRouteStatus'))")]
    [InlineData("Export-ModuleMember -Function $global:CoreExports")]
    [InlineData("Export-ModuleMember -Function @($script:CoreExports; Get-Command Get-PsaRouteSchedule)")]
    [InlineData("Export-ModuleMember -Function @($script:CoreExports, 'Get-PsaRouteSchedule')")]
    [InlineData("$script:CoreExports = @(123)\nExport-ModuleMember -Function $script:CoreExports")]
    [InlineData("$script:CoreExports += 'Get-PsaRouteInternal'\nExport-ModuleMember -Function $script:CoreExports")]
    [InlineData("Export-ModuleMember -Function $script:CoreExports -Alias $unknown")]
    [InlineData("Export-ModuleMember -Function @($script:CoreExports > $null)")]
    [InlineData("Export-ModuleMember -Function $script:CoreExports &")]
    [InlineData("@() | Export-ModuleMember")]
    [InlineData("$script:CoreExports | Export-ModuleMember -Function Get-PsaRouteSchedule")]
    public async Task DoesNotInferNonLiteralListsOrDifferentPipelineSemantics(string export)
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        await WriteAsync(files, export);
        await using var session = new PowerShellSession("unverified-export-lists");
        await AssertNoStatusAsync(files, session);
    }

    [Theory]
    [InlineData("New-Variable -Name CoreExports -Scope Global -Option AllScope -Value @('Get-PsaRouteInternal')")]
    [InlineData("$PSDefaultParameterValues['Export-ModuleMember:Alias'] = 'gpsaRoute'")]
    public async Task ChangedRunspaceBindingRetiresTheProvenExport(string setup)
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        await WriteAsync(files, "Export-ModuleMember -Function $script:CoreExports");
        await using var session = new PowerShellSession("literal-export-list-witness");
        var row = Assert.Single(await session.CompleteEditorAsync(files.Request(Import + "Network\\Get-PsaRouteSt^"), Token),
            candidate => candidate.CompletionText == "Network\\Get-PsaRouteStatus");
        Assert.True(await row.SourceDiskWitness!.IsCurrentAsync(Token));
        await foreach (var entry in (await session.ExecuteAsync(new(setup), Token)).ReadAllAsync(Token))
            Assert.IsNotType<ErrorReceivedEvent>(entry);
        Assert.False(await row.SourceDiskWitness.IsCurrentAsync(Token));
        await AssertNoStatusAsync(files, session);
    }

    [Fact]
    public async Task FolderOrderCannotSupplyAnExportVariableButAReplacementInTheRootCan()
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        var setup = Directory.CreateDirectory(Path.Combine(files.Root, "Setup")).FullName;
        await File.WriteAllTextAsync(Path.Combine(setup, "First.ps1"),
            "$script:CoreExports = @('Get-PsaRouteInternal')", Token);
        await File.WriteAllTextAsync(Path.Combine(setup, "Next.ps1"),
            "$script:CoreExports = @('Get-PsaRouteStatus')", Token);
        const string load = """
            Get-ChildItem -LiteralPath "$PSScriptRoot/Setup" -File -Filter '*.ps1' |
                ForEach-Object { . $_.FullName }
            """ + "\n";
        const string export = "Export-ModuleMember -Function $script:CoreExports";
        await WriteAsync(files, load + export);
        await using var session = new PowerShellSession("folder-order-export-lists", objectInspection: null, preloadBundledManagement: true);
        await AssertNoStatusAsync(files, session);

        await WriteAsync(files, load + "$script:CoreExports = @('Get-PsaRouteStatus')\n" + export);
        var item = Assert.Single(await session.CompleteEditorAsync(files.Request(Import + "Network\\Get-PsaRouteSt^"), Token),
            candidate => candidate.CompletionText == "Network\\Get-PsaRouteStatus");
        Assert.True(await item.SourceDiskWitness!.IsCurrentAsync(Token));
    }

    private static async Task AssertNoStatusAsync(WorkspaceModuleCompletionTests.Files files, PowerShellSession session)
    {
        Assert.DoesNotContain(await session.CompleteEditorAsync(files.Request(Import + "Network\\^"), Token),
            candidate => candidate.ToolTip.StartsWith("Exported by Network", StringComparison.Ordinal));
        Assert.Null(await session.GetWorkspaceModuleDefinitionAsync(files.Request(Import + "Network\\Get-PsaRouteSt^atus"), Token));
    }

    private static async Task<string> WriteAsync(WorkspaceModuleCompletionTests.Files files, string program)
    {
        var helper = Path.Combine(files.Root, "Readings.ps1");
        await File.WriteAllTextAsync(helper, Helper, Token);
        await File.WriteAllTextAsync(files.ModulePath, ModuleHeader + program, Token);
        await File.WriteAllTextAsync(files.ManifestPath, Manifest, Token);
        return helper;
    }
}
