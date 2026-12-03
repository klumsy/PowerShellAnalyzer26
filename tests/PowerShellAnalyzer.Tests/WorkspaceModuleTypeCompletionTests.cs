using System.Management.Automation;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

[Collection("Named module environment")]
public sealed class WorkspaceModuleTypeCompletionTests
{
    private const string UsingModule = "using module '" + WorkspaceNamedModuleTests.Module + "'\n";
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("[PsaRelayReco^]", "PsaRelayRecord", CompletionKind.Type)]
    [InlineData("param([PsaRelayReco^Bad] $record)\n$record", "PsaRelayRecord", CompletionKind.Type)]
    [InlineData("[PsaRelayMode]::Ins^ect", "Inspect", CompletionKind.Property)]
    [InlineData("[PsaRelayRecord]::new().^", "Region", CompletionKind.Property)]
    [InlineData("[PsaRelayRecord]::Defa^", "DefaultMode", CompletionKind.Property)]
    [InlineData("[PsaRelayRecord]::new('West').Regi^", "Region", CompletionKind.Property)]
    [InlineData("[PsaRelayRecord]::new().Sta^", "Station", CompletionKind.Property)]
    [InlineData("$record = [PsaRelayRecord]::new(); $record.For^", "Format(", CompletionKind.Method)]
    [InlineData("param([PsaRelayRecord] $record)\n$record.Regi^", "Region", CompletionKind.Property)]
    [InlineData("function Get-PsaRegion([PsaRelayRecord] $record) { $record.Regi^ }", "Region", CompletionKind.Property)]
    public async Task ProjectsClassAndEnumMetadataWithoutLoadingTheModule(string input, string value, CompletionKind kind)
    {
        using var files = new WorkspaceNamedModuleTests.Fixture();
        using var environment = new WorkspaceNamedModuleTests.ModuleEnvironment();
        var marker = WriteTypes(files, WorkspaceNamedModuleTests.Current);
        await using var session = new PowerShellSession("using-module-types");
        environment.Use(files.ModuleRoot);
        var request = files.Files.Request(UsingModule + input);

        var rows = await session.CompleteEditorAsync(request, Token);
        var item = Assert.Single(rows, row => row.CompletionText == value);
        Assert.Equal(kind, item.Kind);
        Assert.True(await item.SourceDiskWitness!.IsCurrentAsync(Token));
        Assert.InRange(item.ReplacementIndex, UsingModule.Length, request.CaretOffset);
        Assert.InRange(item.ReplacementLength, 0, request.Caller.Text.Length - item.ReplacementIndex);
        if (input.EndsWith("Ins^ect", StringComparison.Ordinal))
            Assert.Equal("Insect", request.Caller.Text.Substring(item.ReplacementIndex, item.ReplacementLength));
        Assert.DoesNotContain(rows, row => row.ListItemText == "InternalOnly");
        Assert.False(File.Exists(marker));
        Assert.Empty(session.NativeRunspace.SessionStateProxy.InvokeCommand.GetCommands(
            WorkspaceNamedModuleTests.Command, CommandTypes.Function, false));
    }

    [Fact]
    public async Task ClassSignaturesFollowNamedVersionSelectionWithoutImporting()
    {
        using var files = new WorkspaceNamedModuleTests.Fixture();
        using var environment = new WorkspaceNamedModuleTests.ModuleEnvironment();
        var marker = WriteTypes(files, WorkspaceNamedModuleTests.Current);
        WriteTypes(files, "1.0.0");
        var oldPath = files.Source("1.0.0");
        var source = await File.ReadAllTextAsync(oldPath, Token);
        await File.WriteAllTextAsync(oldPath, source.Replace("$limit", "$legacyLimit", StringComparison.Ordinal), Token);
        await using var session = new PowerShellSession("named-class-signatures");
        environment.Use(files.ModuleRoot);
        var current = await OpenAsync(UsingModule);
        var pinned = await OpenAsync("using module @{ModuleName='" + WorkspaceNamedModuleTests.Module + "';RequiredVersion='1.0.0'}\n");
        Assert.Equal("limit", Assert.Single(current.Signatures).ActiveParameter);
        Assert.Equal("legacyLimit", Assert.Single(pinned.Signatures).ActiveParameter);
        Assert.EndsWith("/1.0.0/" + WorkspaceNamedModuleTests.Module + ".psm1", pinned.SourceFileName);
        Assert.True(await current.SourceDiskWitness!.IsCurrentAsync(Token));
        Assert.True(await pinned.SourceDiskWitness!.IsCurrentAsync(Token));
        files.WriteVersion("3.0.0");
        WriteTypes(files, "3.0.0");
        Assert.False(await current.SourceDiskWitness.IsCurrentAsync(Token));
        Assert.True(await pinned.SourceDiskWitness.IsCurrentAsync(Token));
        Assert.False(File.Exists(marker));

        async Task<CommandSignatureHelp> OpenAsync(string preamble)
        {
            var request = files.Files.Request(preamble + "[PsaRelayRecord]::new('Pier').Format(^)");
            return Assert.IsType<CommandSignatureHelp>(await session.GetEditorMethodOpeningSignatureHelpAsync(
                new WorkspaceSignatureHelpRequest(request.WorkspaceRoot, request.Caller, request.CaretOffset, request.OpenScripts), Token));
        }
    }

    [Fact]
    public async Task TypeNavigationFollowsTheNamedVersionAndKeepsTheExactDraft()
    {
        using var files = new WorkspaceNamedModuleTests.Fixture();
        using var environment = new WorkspaceNamedModuleTests.ModuleEnvironment();
        var marker = WriteTypes(files, WorkspaceNamedModuleTests.Current);
        WriteTypes(files, "1.0.0", "RegionLegacy");
        var path = files.Source(WorkspaceNamedModuleTests.Current);
        var diskText = await File.ReadAllTextAsync(path, Token);
        var oldPath = files.Source("1.0.0");
        var oldText = await File.ReadAllTextAsync(oldPath, Token);
        var draft = new WorkspaceScriptSnapshot(path, "# Current draft\n" +
            diskText.Replace("$Region", "$RegionDraft", StringComparison.Ordinal), 12);
        await using var session = new PowerShellSession("named-type-navigation");
        environment.Use(files.ModuleRoot);

        var request = files.Files.Request(UsingModule + "[PsaRelayRecord]::new('Beacon').RegionD^raft", draft);
        var candidate = await session.GetSourceTypeDefinitionAsync(request.Caller.Text, request.CaretOffset, request, Token);
        var result = Assert.IsType<SourceTypeDefinitionLocation>(candidate.Location);
        Assert.Same(draft, result.Target);
        Assert.True(result.FromOpenDraft);
        Assert.Equal(draft.Text.IndexOf("$RegionDraft", StringComparison.Ordinal), result.Offset);
        Assert.True(await result.Witness!.IsCurrentAsync(Token));

        request = files.Files.Request("using module @{ModuleName='" + WorkspaceNamedModuleTests.Module +
            "';RequiredVersion='1.0.0'}\n[PsaRelayRecord]::new('Beacon').RegionL^egacy", draft);
        var pinned = Assert.IsType<SourceTypeDefinitionLocation>(
            (await session.GetSourceTypeDefinitionAsync(request.Caller.Text, request.CaretOffset, request, Token)).Location);
        Assert.Equal(oldPath, pinned.Target!.SourcePath);
        Assert.False(pinned.FromOpenDraft);
        Assert.Equal(oldText.IndexOf("$RegionLegacy", StringComparison.Ordinal), pinned.Offset);
        Assert.True(await pinned.Witness!.IsCurrentAsync(Token));

        files.WriteVersion("3.0.0");
        WriteTypes(files, "3.0.0", "RegionFuture");
        Assert.False(await result.Witness.IsCurrentAsync(Token));
        Assert.True(await pinned.Witness.IsCurrentAsync(Token));
        await File.WriteAllTextAsync(oldPath, "# Changed on disk\n" + oldText, Token);
        Assert.False(await pinned.Witness.IsCurrentAsync(Token));
        Assert.False(File.Exists(marker));
        Assert.Empty(session.NativeRunspace.SessionStateProxy.InvokeCommand.GetCommands(
            WorkspaceNamedModuleTests.Command, CommandTypes.Function, false));
    }

    [Fact]
    public async Task VersionAndOpenDraftWitnessControlWhichTypeMembersAreVisible()
    {
        using var files = new WorkspaceNamedModuleTests.Fixture();
        using var environment = new WorkspaceNamedModuleTests.ModuleEnvironment();
        WriteTypes(files, WorkspaceNamedModuleTests.Current);
        await using var session = new PowerShellSession("module-type-witness");
        environment.Use(files.ModuleRoot);
        var request = files.Files.Request(UsingModule + "[PsaRelayRecord]::new().Reg^");
        var old = Assert.Single(await session.CompleteEditorAsync(request, Token), item => item.CompletionText == "Region");
        files.WriteVersion("3.0.0");
        WriteTypes(files, "3.0.0", "RegionLabel");
        Assert.False(await old.SourceDiskWitness!.IsCurrentAsync(Token));
        Assert.Contains(await session.CompleteEditorAsync(request, Token), item => item.CompletionText == "RegionLabel");

        var source = files.Source("3.0.0");
        var draft = new WorkspaceScriptSnapshot(source, (await File.ReadAllTextAsync(source, Token))
            .Replace("RegionLabel", "RegionDraft", StringComparison.Ordinal), 7);
        var edited = await session.CompleteEditorAsync(files.Files.Request(UsingModule + "[PsaRelayRecord]::new().Reg^", draft), Token);
        Assert.Contains(edited, item => item.CompletionText == "RegionDraft");
        Assert.DoesNotContain(edited, item => item.CompletionText == "RegionLabel");
    }

    [Fact]
    public async Task PreservesNativeUsingModuleRootTypeVisibilityAndBehavior()
    {
        using var files = new WorkspaceNamedModuleTests.Fixture();
        using var environment = new WorkspaceNamedModuleTests.ModuleEnvironment();
        WriteTypes(files, WorkspaceNamedModuleTests.Current);
        var module = files.Source(WorkspaceNamedModuleTests.Current);
        var manifest = Path.ChangeExtension(module, ".psd1");
        await File.WriteAllTextAsync(Path.Combine(Path.GetDirectoryName(module)!, "InternalTypes.psm1"),
            "class PsaNestedRelayType { [string] $HiddenFromCaller }", Token);
        await File.WriteAllTextAsync(manifest, (await File.ReadAllTextAsync(manifest, Token)).Replace("RootModule =",
            "NestedModules = @('InternalTypes.psm1')\n    RootModule =", StringComparison.Ordinal), Token);
        await using var session = new PowerShellSession("module-type-root-visibility");
        environment.Use(files.ModuleRoot);
        Assert.DoesNotContain(await session.CompleteEditorAsync(files.Files.Request(UsingModule + "[PsaNestedRelayTy^]"), Token),
            item => item.CompletionText == "PsaNestedRelayType");
        var native = UsingModule + """
            $r = [PsaRelayRecord]::new()
            $r.Station = 'Beacon'
            $r.Region = 'North'
            $r.Station
            $r.Region
            [string][PsaRelayRecord]::DefaultMode
            $r.Format(3)
            if ('PsaNestedRelayType' -as [type]) { 'Nested type leaked' }
            """;
        await File.WriteAllTextAsync(files.Files.CallerPath, native, Token);
        var events = await session.ExecuteAsync(new($"& '{files.Files.CallerPath.Replace("'", "''", StringComparison.Ordinal)}'"), Token);
        ExecutionSummary? result = null;
        await foreach (var item in events.ReadAllAsync(Token))
        {
            Assert.IsNotType<ErrorReceivedEvent>(item);
            if (item is ExecutionCompletedEvent completed) result = completed.Summary;
        }
        Assert.Equal(new object[] { "Beacon", "North", "Inspect", "3" }, Assert.IsType<ExecutionSummary>(result).OutputObjects);

        // Saved declarations which match the still-loaded native AST remain usable.
        var loaded = Assert.Single(await session.CompleteEditorAsync(files.Files.Request(UsingModule + "[PsaRelayRecord]::new().Reg^"), Token),
            row => row.CompletionText == "Region");
        Assert.True(await loaded.SourceDiskWitness!.IsCurrentAsync(Token));
        var draft = new WorkspaceScriptSnapshot(module, (await File.ReadAllTextAsync(module, Token))
            .Replace("$Region", "$RegionDraft", StringComparison.Ordinal), 10);
        Assert.DoesNotContain(await session.CompleteEditorAsync(files.Files.Request(UsingModule + "[PsaRelayRecord]::new().Reg^", draft), Token),
            row => row.CompletionText == "RegionDraft");
    }

    internal static string WriteTypes(WorkspaceNamedModuleTests.Fixture files, string version, string regionProperty = "Region")
    {
        var source = files.Source(version);
        var marker = Path.Combine(files.Files.Root, "constructor-executed.txt");
        var types = $$"""
            enum PsaRelayMode { Inspect = 8; Repair = 16 }
            class PsaRelayBase {
                [string] $Station
            }
            class PsaRelayRecord : PsaRelayBase {
                static [PsaRelayMode] $DefaultMode = [PsaRelayMode]::Inspect
                [string] ${{regionProperty}}
                hidden [string] $InternalOnly
                PsaRelayRecord() {}
                PsaRelayRecord([string] $target) {
                    [System.IO.File]::WriteAllText('{{marker.Replace("'", "''", StringComparison.Ordinal)}}', $target)
                }
                [string] Format([int] $limit) { return [string] $limit }
            }
            """;
        File.WriteAllText(source, types + "\n" + File.ReadAllText(source));
        return marker;
    }
}
