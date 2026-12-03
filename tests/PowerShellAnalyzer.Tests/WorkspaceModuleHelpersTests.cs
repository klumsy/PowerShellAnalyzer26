using System.Management.Automation;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class WorkspaceModuleHelpersTests
{
    internal const string RelativeLeaf = "Public/Commands/Get-PsaObservatoryReading.ps1";
    internal const string Command = "Get-PsaObservatoryReading";
    internal const string ManifestImport = "using module './Network.psd1'\n";
    internal const string Leaf = """
        # Read the last saved observation for a site.
        function Get-PsaObservatoryReading {
            [CmdletBinding()]
            param([ValidateSet('North Lab', 'South Ridge')][string]$Station, [int]$Batch)
            Get-PsaObservatoryCalibration
        }
        """;
    private const string Loader = ". \"$PSScriptRoot/Public/Load-Commands.ps1\"\n. \"$PSScriptRoot/Private/Get-Calibration.ps1\"\n";
    private const string PublicLoader = ". \"${PSScriptRoot}/Commands/Get-PsaObservatoryReading.ps1\"\n";
    private const string Exports = "Export-ModuleMember -Function Get-PsaObservatoryReading -Alias psareading";
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task StaticExportsMatchAnExplicitPowerShellImport(bool manifest, bool joined)
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        var target = await WriteFixtureAsync(files, Token);
        if (joined)
        {
            await File.WriteAllTextAsync(files.ModulePath, """
                . (Join-Path $PSScriptRoot 'Public/Load-Commands.ps1')
                . (Join-Path -Path $PSScriptRoot -ChildPath 'Private/Get-Calibration.ps1')
                """ + "\n" + Exports, Token);
            await File.WriteAllTextAsync(Path.Combine(files.Root, "Public", "Load-Commands.ps1"), """
                . (Microsoft.PowerShell.Management\Join-Path -ChildPath 'Commands/Get-PsaObservatoryReading.ps1' -Path $PSScriptRoot)
                Set-Alias psareading Get-PsaObservatoryReading
                """, Token);
        }
        await using var session = new PowerShellSession("split-source-exports");
        var prefix = manifest ? ManifestImport : "Import-Module -Name \"$PSScriptRoot/Route.psm1\" -Force\n";
        var name = manifest ? "Network" : "Route";
        var rows = await session.CompleteEditorAsync(files.Request(prefix + $"{name}\\^"), Token);
        Assert.Equal(new[] { $"{name}\\{Command}", $"{name}\\psareading" }, rows
            .Where(row => row.ToolTip.StartsWith($"Exported by {name}", StringComparison.Ordinal))
            .Select(row => row.CompletionText).Order(StringComparer.OrdinalIgnoreCase));
        Assert.All(rows.Where(row => row.ToolTip.StartsWith($"Exported by {name}", StringComparison.Ordinal)),
            row => Assert.Contains(RelativeLeaf, row.ToolTip));

        var location = Assert.IsType<WorkspaceModuleDefinitionLocation>(await session.GetWorkspaceModuleDefinitionAsync(
            files.Request(prefix + $"{name}\\psa^reading"), Token));
        Assert.Equal(target, location.Target.SourcePath);
        Assert.Equal(Leaf.IndexOf(Command, StringComparison.Ordinal), location.NameOffset);
        var discovery = session.NativeRunspace.SessionStateProxy.InvokeCommand;
        Assert.Empty(discovery.GetCommands(Command, CommandTypes.Function, false));
        Assert.Empty(discovery.GetCommands("psareading", CommandTypes.Alias, false));

        var path = (manifest ? files.ManifestPath : files.ModulePath).Replace("'", "''", StringComparison.Ordinal);
        var execution = await session.ExecuteAsync(new ExecutionRequest(
            $"(Import-Module -Name '{path}' -PassThru -ErrorAction Stop).ExportedCommands.Keys; {name}\\psareading"), Token);
        ExecutionSummary? summary = null;
        await foreach (var item in execution.ReadAllAsync(Token))
        {
            Assert.IsNotType<ErrorReceivedEvent>(item);
            if (item is ExecutionCompletedEvent completed) summary = completed.Summary;
        }
        var output = Assert.IsType<ExecutionSummary>(summary).OutputObjects.Select(Assert.IsType<string>).ToArray();
        Assert.Equal("corrected", output.Last());
        Assert.Equal(new[] { Command, "psareading" }, output.SkipLast(1).Order(StringComparer.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task OpenHelperDraftSuppliesValuesSignatureAndReferencesWithTheWholeGraphWitness()
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        var target = await WriteFixtureAsync(files, Token);
        var draft = new WorkspaceScriptSnapshot(target, "# Unpublished change\n" + Leaf.Replace("$Station", "$Site", StringComparison.Ordinal), 3);
        await using var session = new PowerShellSession("split-source-drafts");
        var rows = await session.CompleteEditorAsync(files.Request(ManifestImport + $"Network\\{Command} -Site No^pe", draft), Token);
        var choice = Assert.Single(rows, row => row.CompletionText == "'North Lab'");
        Assert.Equal(4, choice.ReplacementLength);

        var call = files.Request(ManifestImport + $"Network\\{Command} -Site 'North ^Lab'", draft);
        var signature = Assert.IsType<CommandSignatureHelp>(await session.GetEditorCommandSignatureHelpAsync(
            new(call.WorkspaceRoot, call.Caller, call.CaretOffset, call.OpenScripts), Token));
        Assert.Equal(CommandSignatureSource.LocalModuleDraft, signature.Source);
        Assert.Equal(RelativeLeaf, signature.SourceFileName);
        Assert.Equal("Site", Assert.Single(signature.Signatures).ActiveParameter);
        var jump = Assert.IsType<WorkspaceModuleDefinitionLocation>(await session.GetWorkspaceModuleDefinitionAsync(
            files.Request(ManifestImport + "Network\\Get-PsaObservatory^Reading", draft), Token));
        Assert.Same(draft, jump.Target);
        var caller = new WorkspaceSource(files.CallerPath, "Caller.ps1", call.Caller.Text, null);
        var declaration = new WorkspaceSource(target, RelativeLeaf, draft.Text, null);
        var references = Assert.IsType<WorkspaceReferences>(await session.FindWorkspaceReferencesAsync(new(files.Root, caller,
            caller.Text.IndexOf(Command, StringComparison.Ordinal), new([caller, declaration], 0, false), [draft]), Token));
        Assert.Equal(new[] { declaration, caller }, references.Entries.Select(entry => entry.Source));
        Assert.True(await jump.DiskWitness.IsCurrentAsync(Token));
        Assert.True(await signature.SourceDiskWitness!.IsCurrentAsync(Token));
        Assert.True(await references.AnchorWitness!.IsCurrentAsync(Token));

        var intermediate = Path.Combine(files.Root, "Public", "Load-Commands.ps1");
        await File.AppendAllTextAsync(intermediate, "# loader changed", Token);
        Assert.False(await jump.DiskWitness.IsCurrentAsync(Token));
        Assert.False(await signature.SourceDiskWitness.IsCurrentAsync(Token));
        Assert.False(await references.AnchorWitness.IsCurrentAsync(Token));
    }

    [Theory]
    [InlineData(". $loader")]
    [InlineData(". \"$PSScriptRoot/Missing.ps1\"")]
    [InlineData(". \"$PSScriptRoot/../Outside.ps1\"")]
    [InlineData(". \"$PSScriptRoot/Public/Load-Commands.ps1\"")]
    [InlineData(". (Join-Path $PSScriptRoot 'Public/*.ps1')")]
    [InlineData(". (Join-Path $PSScriptRoot '../Outside.ps1')")]
    [InlineData("function Get-PsaObservatoryReading {}")]
    [InlineData("if ($true) { . \"$PSScriptRoot/Other.ps1\" }")]
    public async Task DoesNotProjectAPartialModuleWhenOneBindingCannotBeProven(string unknown)
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        await WriteFixtureAsync(files, Token);
        await File.WriteAllTextAsync(files.ModulePath, Loader + unknown + "\n" + Exports, Token);
        await using var session = new PowerShellSession("split-source-undetermined");
        var rows = await session.CompleteEditorAsync(files.Request(ManifestImport + "Network\\^"), Token);
        Assert.DoesNotContain(rows, row => row.ToolTip.StartsWith("Exported by Network", StringComparison.Ordinal));
        Assert.Null(await session.GetWorkspaceModuleDefinitionAsync(
            files.Request(ManifestImport + "Network\\Get-PsaObservatory^Reading"), Token));
    }

    [Fact]
    public async Task DoesNotRunAnUnverifiedHelperOnAnySourceAnalysisRoute()
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        var target = await WriteFixtureAsync(files, Token);
        var marker = Path.Combine(files.Root, "helper-executed");
        await File.AppendAllTextAsync(target,
            $"\n[IO.File]::WriteAllText('{marker.Replace("'", "''", StringComparison.Ordinal)}', 'unexpected')", Token);
        await using var session = new PowerShellSession("split-source-no-execution");
        var rows = await session.CompleteEditorAsync(files.Request(ManifestImport + "Network\\^"), Token);
        Assert.DoesNotContain(rows, row => row.ToolTip.StartsWith("Exported by Network", StringComparison.Ordinal));
        var request = files.Request(ManifestImport + $"Network\\{Command} -Station 'North ^Lab'");
        Assert.Null(await session.GetEditorCommandSignatureHelpAsync(
            new(request.WorkspaceRoot, request.Caller, request.CaretOffset, request.OpenScripts), Token));
        Assert.Null(await session.GetWorkspaceModuleDefinitionAsync(
            files.Request(ManifestImport + "Network\\Get-PsaObservatory^Reading"), Token));
        Assert.False(File.Exists(marker));
    }

    internal static async Task<string> WriteFixtureAsync(WorkspaceModuleCompletionTests.Files files, CancellationToken token)
    {
        var target = Path.Combine(files.Root, RelativeLeaf.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        Directory.CreateDirectory(Path.Combine(files.Root, "Private"));
        await File.WriteAllTextAsync(target, Leaf, token);
        await File.WriteAllTextAsync(Path.Combine(files.Root, "Public", "Load-Commands.ps1"),
            PublicLoader + "Set-Alias psareading Get-PsaObservatoryReading", token);
        await File.WriteAllTextAsync(Path.Combine(files.Root, "Private", "Get-Calibration.ps1"),
            "function Get-PsaObservatoryCalibration { 'corrected' }", token);
        await File.WriteAllTextAsync(files.ModulePath, Loader + Exports, token);
        await File.WriteAllTextAsync(files.ManifestPath, """
            @{
                RootModule = 'Route.psm1'
                ModuleVersion = '1.0.0'
                FunctionsToExport = @('Get-PsaObservatoryReading')
                AliasesToExport = @('psareading')
                CmdletsToExport = @()
            }
            """, token);
        return target;
    }
}
