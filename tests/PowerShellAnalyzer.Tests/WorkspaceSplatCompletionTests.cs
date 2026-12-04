using System.Management.Automation;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class WorkspaceSplatCompletionTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;
    internal const string ModulePrefix = "using module './Network.psd1'\n";
    internal const string Consumer = "Network\\Get-PsaRouteStatus @route";

    [Theory]
    [InlineData("$route = @{ 'Re^Old' = 'East Edge' }\n", "ReOld", "Region", CompletionKind.ParameterName)]
    [InlineData("$route = @{ Ro^Old = '17' }\n", "RoOld", "RouteId", CompletionKind.ParameterName)]
    [InlineData("$route = @{ Ro^ }\n", "Ro", "RouteId", CompletionKind.ParameterName)]
    [InlineData("$route = @{ Region = 'Ea^Old' }\n", "'EaOld'", "'East Edge'", CompletionKind.ParameterValue)]
    [InlineData("$route = @{ Region = \"Ea^Old\" }\n", "\"EaOld\"", "\"East Edge\"", CompletionKind.ParameterValue)]
    [InlineData("$route = @{ Region = ^ }\n", "", "'East Edge'", CompletionKind.ParameterValue)]
    [InlineData("$route = @{\n    Region = 'Ea^Old'\n}\n", "'EaOld'", "'East Edge'", CompletionKind.ParameterValue)]
    public async Task CompletesExactWorkspaceModuleSlotsWithoutImporting(string table, string replaced, string expected, CompletionKind kind)
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        await using var session = new PowerShellSession("workspace-splat");
        var request = files.Request(ModulePrefix + table + Consumer);
        var rows = await session.CompleteEditorAsync(request, Token);
        var row = Assert.Single(rows, item => item.CompletionText == expected);
        Assert.Equal(kind, row.Kind);
        Assert.Equal(replaced, request.Caller.Text.Substring(row.ReplacementIndex, row.ReplacementLength));
        if (replaced.Length == 0) Assert.Equal(request.CaretOffset, row.ReplacementIndex);
        Assert.Contains("Route.psm1", row.ToolTip, StringComparison.Ordinal);
        Assert.NotNull(row.SourceDiskWitness);
        Assert.True(await row.SourceDiskWitness.IsCurrentAsync(Token));
        Assert.Empty(session.NativeRunspace.SessionStateProxy.InvokeCommand.GetCommands(
            "Get-PsaRouteStatus", CommandTypes.Function, nameIsPattern: false));
        await File.AppendAllTextAsync(files.ManifestPath, "\n# changed after capture", Token);
        Assert.False(await row.SourceDiskWitness.IsCurrentAsync(Token));
    }

    [Fact]
    public async Task FiltersKeysUsingExplicitArgumentsAndCanonicalAliases()
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        await File.WriteAllTextAsync(files.ModulePath, """
            function Get-PsaRouteStatus {
                [CmdletBinding(DefaultParameterSetName = 'ByRegion')]
                param(
                    [Parameter(ParameterSetName = 'ById')][string] $RouteId,
                    [Parameter(ParameterSetName = 'ByRegion')][Alias('Zone')][ValidateSet('East','West')][string] $Region,
                    [Parameter(ParameterSetName = 'ByRegion')][switch] $Refresh
                )
            }
            Export-ModuleMember -Function Get-PsaRouteStatus
            """, Token);
        await using var session = new PowerShellSession("workspace-splat-sets");
        var keys = await session.CompleteEditorAsync(files.Request(ModulePrefix + "$route = @{ R^ = 'East' }\n" +
            Consumer + " -Refresh"), Token);
        Assert.Equal(["Region"], keys.Select(row => row.CompletionText));
        var values = await session.CompleteEditorAsync(files.Request(ModulePrefix + "$route = @{ Zone = 'E^' }\n" +
            Consumer + " -Refresh"), Token);
        Assert.Equal(["'East'"], values.Select(row => row.CompletionText));
        Assert.Empty(await session.CompleteEditorAsync(files.Request(ModulePrefix + "$route = @{ Zone = 'E^' }\n" +
            Consumer + " -Region West"), Token));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task CompletesDotSourcedHelpersAndCompanionScripts(bool companion, bool value)
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        var dependency = Path.Combine(files.Root, "Segment.ps1");
        var marker = Path.Combine(files.Root, "ran");
        var declaration = "param([ValidateSet('North Dock','North Ridge')][string]$Station, [switch]$IncludeMap)\n" +
            $"[IO.File]::WriteAllText('{marker.Replace("'", "''", StringComparison.Ordinal)}', 'unexpected')";
        await File.WriteAllTextAsync(dependency, companion ? declaration : "function Get-PsaSegment { " + declaration + " }", Token);
        await using var session = new PowerShellSession("workspace-splat-companion");
        var table = value ? "$route = @{ Station = 'No^Old' }\n" : "$route = @{ St^Old = 'North Dock' }\n";
        var text = companion ? table + "& \"$PSScriptRoot/Segment.ps1\" @route" :
            "$setup = @{ Status = 'Current' }\n. \"$PSScriptRoot/Segment.ps1\"\n$late = @('North', 'East')\n" +
            table + "Get-PsaSegment @route";
        var rows = await session.CompleteEditorAsync(files.Request(text), Token);
        Assert.Equal(value ? ["'North Dock'", "'North Ridge'"] : new[] { "Station" }, rows.Select(row => row.CompletionText));
        Assert.All(rows, row => Assert.Contains("Segment.ps1", row.ToolTip, StringComparison.Ordinal));
        Assert.False(File.Exists(marker));
        Assert.Empty(session.NativeRunspace.SessionStateProxy.InvokeCommand.GetCommands(
            "Get-PsaSegment", CommandTypes.Function, nameIsPattern: false));
    }

    [Fact]
    public async Task ARelativeScriptUsesAndRechecksTheCurrentRunspaceLocation()
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        var peer = Directory.CreateDirectory(Path.Combine(files.Root, "Peer"));
        await File.WriteAllTextAsync(Path.Combine(files.Root, "Job.ps1"), "param([ValidateSet('East')][string]$Region)", Token);
        await File.WriteAllTextAsync(Path.Combine(peer.FullName, "Job.ps1"), "param([ValidateSet('Elsewhere')][string]$Region)", Token);
        await using var session = new PowerShellSession("workspace-splat-relative");
        var request = files.Request("$route = @{ Region = 'E^' }\n& './Job.ps1' @route");
        await SetLocationAsync(files.Root);
        var first = Assert.Single(await session.CompleteEditorAsync(request, Token));
        Assert.Equal("'East'", first.CompletionText);
        Assert.NotNull(first.SourceDiskWitness);
        Assert.True(await first.SourceDiskWitness.IsCurrentAsync(Token));
        await SetLocationAsync(peer.FullName);
        Assert.False(await first.SourceDiskWitness.IsCurrentAsync(Token));
        Assert.Equal("'Elsewhere'", Assert.Single(await session.CompleteEditorAsync(request, Token)).CompletionText);

        async Task SetLocationAsync(string path)
        {
            var command = $"Set-Location -LiteralPath '{path.Replace("'", "''", StringComparison.Ordinal)}'";
            var reader = await session.ExecuteAsync(new ExecutionRequest(command), Token);
            await foreach (var item in reader.ReadAllAsync(Token)) Assert.IsNotType<ErrorReceivedEvent>(item);
        }
    }

    [Fact]
    public async Task OpenModuleDraftSuppliesMetadataInsteadOfTheOlderDiskVersion()
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        await using var session = new PowerShellSession("workspace-splat-draft");
        var draft = new WorkspaceScriptSnapshot(files.ModulePath,
            "function Get-PsaRouteStatus { param([ValidateSet('Draft East')][string]$Region) }\n" +
            "Export-ModuleMember -Function Get-PsaRouteStatus", 27);
        var request = files.Request(ModulePrefix + "$route = @{ Region = 'Dr^' }\n" + Consumer, draft);
        Assert.Equal("'Draft East'", Assert.Single(await session.CompleteEditorAsync(request, Token)).CompletionText);
    }

    [Theory]
    [InlineData("$route = @{ Re^ = (Get-Date) }\n" + Consumer)]
    [InlineData("$route = @{ Re^ = 'East' }\n" + Consumer + "\n" + Consumer)]
    [InlineData("$route = @{ Re^ = 'East' }\n$route.Region = 'West'\n" + Consumer)]
    [InlineData("$route = @{ Re^ = 'East' }\n$target = 'Get-PsaRouteStatus'\n& $target @route")]
    [InlineData("$route = @{ Re^ = 'East' }\n" + Consumer + " -Re West")]
    public async Task DoesNotClaimAWorkspaceBindingForAnUnsafeOrAmbiguousSplat(string source)
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        await using var session = new PowerShellSession("workspace-splat-ambiguous");
        var result = await session.CompleteEditorAsync(files.Request(ModulePrefix + source), Token);
        Assert.DoesNotContain(result, row => row.SourceDiskWitness is not null || row.CompletionText == "Region");
    }
}
