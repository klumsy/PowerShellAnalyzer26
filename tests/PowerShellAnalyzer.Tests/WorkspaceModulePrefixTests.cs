using System.Management.Automation;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class WorkspaceModulePrefixTests
{
    private const string Import = "Import-Module -Prefix 'Lab' -Name \"$PSScriptRoot/Network.psd1\" -Force\n";
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("Get-LabPsaRouteSt^Old # untouched", "Get-LabPsaRouteStatus", "Get-LabPsaRouteStOld")]
    [InlineData("LabgpRo^Old", "LabgpRoute", "LabgpRoOld")]
    [InlineData("LabgpRoute -Re^Old", "-Region", "-ReOld")]
    [InlineData("Network\\Get-LabPsaRouteStatus -Region Ea^Old", "'East Lab'", "EaOld")]
    public async Task CompletesPrefixedFunctionsAliasesAndArgumentsFromTheOriginalSource(string command, string expected, string replaced)
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        await using var session = new PowerShellSession("literal-module-prefix");
        var request = files.Request(Import + command);
        var candidate = Assert.Single(await session.CompleteEditorAsync(request, Token), row => row.CompletionText == expected);
        Assert.Equal(replaced, request.Caller.Text.Substring(candidate.ReplacementIndex, candidate.ReplacementLength));
        Assert.Contains("Route.psm1", candidate.ToolTip);
        Assert.True(await candidate.SourceDiskWitness!.IsCurrentAsync(Token));
        Assert.Empty(session.NativeRunspace.SessionStateProxy.InvokeCommand.GetCommands("Get-LabPsaRouteStatus",
            CommandTypes.Function, nameIsPattern: false));
    }

    [Fact]
    public async Task SignatureDefinitionAndRecordFieldsUseTheSamePrefixedBinding()
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        const string module = """
            function Get-PsaRouteStatus {
                param([ValidateSet('East','West')][string] $Region)
                [pscustomobject]@{ Name = 'North relay'; Link = @{ SignalDb = -43 } }
            }
            Set-Alias gpRoute Get-PsaRouteStatus
            Export-ModuleMember -Function Get-PsaRouteStatus -Alias gpRoute
            """;
        await File.WriteAllTextAsync(files.ModulePath, module, Token);
        await using var session = new PowerShellSession("prefixed-source-tools");
        var signatureRequest = files.Request(Import + "LabgpRoute -Region E^ast");
        var signature = Assert.IsType<CommandSignatureHelp>(await session.GetEditorCommandSignatureHelpAsync(
            new(signatureRequest.WorkspaceRoot, signatureRequest.Caller, signatureRequest.CaretOffset, []), Token));
        Assert.Equal("LabgpRoute", signature.InvocationName);
        var request = files.Request(Import + "Get-LabPsa^RouteStatus -Region East");
        var definition = await session.GetWorkspaceModuleDefinitionAsync(request, Token);
        Assert.NotNull(definition);
        Assert.Equal(files.ModulePath, definition.Target.SourcePath);
        Assert.Equal("Get-PsaRouteStatus", definition.Name);
        var member = Assert.Single(await session.CompleteEditorAsync(files.Request(Import + "(LabgpRoute -Region East).Link.Sig^Old"), Token),
            item => item.CompletionText == "SignalDb");
        Assert.True(await member.SourceDiskWitness!.IsCurrentAsync(Token));
        Assert.True(await signature.SourceDiskWitness!.IsCurrentAsync(Token));
        await File.AppendAllTextAsync(files.ModulePath, "\n# changed source", Token);
        Assert.False(await member.SourceDiskWitness.IsCurrentAsync(Token));
        Assert.False(await signature.SourceDiskWitness.IsCurrentAsync(Token));
    }

    [Theory]
    [InlineData("Import-Module \"$PSScriptRoot/Network.psd1\"\n", "Coast")]
    [InlineData("using module './Network.psd1'\n", "Coast")]
    [InlineData("Import-Module (Join-Path $PSScriptRoot 'Network.psd1') -Prefix:Lab\n", "Lab")]
    [InlineData("Import-Module \"$PSScriptRoot/Network.psd1\" -Prefix ''\n", "Coast")]
    public async Task ManifestDefaultAndExplicitOverrideAgreeWithNativePowerShell(string import, string prefix)
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        var manifest = await File.ReadAllTextAsync(files.ManifestPath, Token);
        await File.WriteAllTextAsync(files.ManifestPath, manifest.Replace("ModuleVersion", "DefaultCommandPrefix = 'Coast'\nModuleVersion",
            StringComparison.Ordinal), Token);
        var name = $"Get-{prefix}PsaRouteStatus";
        var alias = $"{prefix}gpRoute";
        await using var session = new PowerShellSession("prefixed-manifest");
        var rows = await session.CompleteEditorAsync(files.Request(import + $"Get-{prefix}PsaRoute^Old"), Token);
        Assert.Contains(rows, item => item.CompletionText == name && item.SourceDiskWitness is not null);
        Assert.DoesNotContain(await session.CompleteEditorAsync(files.Request(import + "Network\\Get-PsaRoute^Old"), Token),
            item => item.CompletionText == "Network\\Get-PsaRouteStatus");
        Assert.DoesNotContain(await session.CompleteEditorAsync(files.Request(import + $"Network\\{prefix}gpRo^Old"), Token),
            item => item.CompletionText == $"Network\\{alias}");
        Assert.Empty(session.NativeRunspace.SessionStateProxy.InvokeCommand.GetCommands(name, CommandTypes.Function, false));

        await File.WriteAllTextAsync(files.CallerPath, import + $"[string](Get-Command {name}).Name\n[string](Get-Alias {alias}).Definition", Token);
        var result = await ExecuteAsync(session, "& '" + files.CallerPath.Replace("'", "''", StringComparison.Ordinal) + "'");
        Assert.Equal([name, name], result);
    }

    [Theory]
    [InlineData("-Prefix $prefix")]
    [InlineData("-Prefix Lab -Prefix QA")]
    [InlineData("-Prefix Lab -NoClobber")]
    [InlineData("-Pre Lab")]
    [InlineData("-Prefix Lab -Function 'Get-Unrelated'")]
    public async Task DoesNotGuessAtDynamicOrSelectiveImports(string arguments)
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        await using var session = new PowerShellSession("unproven-prefix");
        var request = files.Request($"$prefix = 'Lab'\nImport-Module \"$PSScriptRoot/Network.psd1\" {arguments}\nGet-LabPsaRoute^Old");
        Assert.DoesNotContain(await session.CompleteEditorAsync(request, Token), row => row.CompletionText == "Get-LabPsaRouteStatus");
    }

    [Fact]
    public async Task ChangingImportDefaultsOrInstallingALiveBindingRetiresOpenRows()
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        await using var session = new PowerShellSession("module-prefix-witness");
        var row = Assert.Single(await session.CompleteEditorAsync(files.Request(Import + "Get-LabPsaRoute^Old"), Token),
            item => item.CompletionText == "Get-LabPsaRouteStatus");
        var witness = row.SourceDiskWitness!;
        Assert.True(await witness.IsCurrentAsync(Token));
        await ExecuteAsync(session, "$PSDefaultParameterValues['Import-Module:NoClobber'] = $true");
        Assert.False(await witness.IsCurrentAsync(Token));
        await ExecuteAsync(session, "$PSDefaultParameterValues.Clear()");
        Assert.True(await witness.IsCurrentAsync(Token));
        await ExecuteAsync(session, "function Get-LabPsaRouteStatus { 'A different source' }");
        Assert.False(await witness.IsCurrentAsync(Token));
    }

    [Fact]
    public async Task AlreadyImportedQualifiedFunctionsKeepNativeParameterCompletion()
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        await using var session = new PowerShellSession("loaded-prefixed-command");
        await ExecuteAsync(session, $"Import-Module '{files.ManifestPath.Replace("'", "''", StringComparison.Ordinal)}' -Prefix Lab");
        var rows = await session.CompleteEditorAsync(files.Request(Import + "Network\\Get-LabPsaRouteStatus -Rou^"), Token);
        Assert.Contains(rows, row => row is { Kind: CompletionKind.ParameterName, CompletionText: "-RouteId" });
    }

    private static async Task<IReadOnlyList<string>> ExecuteAsync(PowerShellSession session, string script)
    {
        var events = await session.ExecuteAsync(new ExecutionRequest("$ErrorActionPreference = 'Stop'\n" + script), Token);
        await foreach (var item in events.ReadAllAsync(Token))
            if (item is ExecutionCompletedEvent completed)
            {
                Assert.Empty(completed.Summary.Errors);
                return completed.Summary.OutputObjects.Select(output => (string)PSObject.AsPSObject(output!).BaseObject).ToArray();
            }
        throw new InvalidOperationException("The pipeline did not finish.");
    }
}
