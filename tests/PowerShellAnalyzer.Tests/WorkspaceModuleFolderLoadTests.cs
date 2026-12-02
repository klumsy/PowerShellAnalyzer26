using System.Management.Automation;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class WorkspaceModuleFolderLoadTests
{
    private const string ManifestImport = WorkspaceModuleHelpersTests.ManifestImport;
    private const string Command = WorkspaceModuleHelpersTests.Command;
    internal const string Loop = "foreach ($part in Get-ChildItem -LiteralPath \"$PSScriptRoot/Public\" -Filter '*.ps1' -File) { . $part.FullName }";
    private const string Wildcard = "Get-ChildItem -Path \"${PSScriptRoot}/Public/*.ps1\" | ForEach-Object { . $_.FullName }";
    private const string Qualified = "Microsoft.PowerShell.Management\\Get-ChildItem $PSScriptRoot/Public -Filter *.ps1 | " +
        "Microsoft.PowerShell.Core\\ForEach-Object -Process { . $PSItem.FullName }";
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(Loop)]
    [InlineData(Wildcard)]
    [InlineData(Qualified)]
    [InlineData("foreach ($part in (Get-ChildItem -File \"$PSScriptRoot/Public/*.ps1\")) { . $part.FullName }")]
    [InlineData("foreach ($part in @(Get-ChildItem -LiteralPath \"$PSScriptRoot/Public\" -Filter '*.ps1')) { . $part.FullName }")]
    public async Task StaticCandidatesMatchNativeImportWithoutRunningTheLoader(string loader)
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        var target = await WriteFixtureAsync(files, loader, Token);
        await using var session = WorkspaceSession("folder-loader-native");
        var rows = await session.CompleteEditorAsync(files.Request(ManifestImport + "Network\\^"), Token);
        var exports = rows.Where(row => row.ToolTip.StartsWith("Exported by Network", StringComparison.Ordinal))
            .Select(row => row.CompletionText).Order(StringComparer.OrdinalIgnoreCase).ToArray();
        Assert.Equal(new[] { $"Network\\{Command}", "Network\\psareading" }, exports);
        var definition = await session.GetWorkspaceModuleDefinitionAsync(files.Request(ManifestImport + "Network\\psa^reading"), Token);
        Assert.Equal(target, definition?.Target.SourcePath);
        Assert.Empty(session.NativeRunspace.SessionStateProxy.InvokeCommand.GetCommands(Command, CommandTypes.Function, false));

        var path = files.ManifestPath.Replace("'", "''", StringComparison.Ordinal);
        var actual = await ExecuteAsync(session,
            $"(Import-Module -Name '{path}' -PassThru -ErrorAction Stop).ExportedCommands.Keys; Network\\psareading");
        Assert.Equal("corrected", actual.Last());
        Assert.Equal(exports, actual.SkipLast(1).Cast<string>().Select(name => "Network\\" + name).Order(StringComparer.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task AddAndRemoveInvalidateDefinitionSignatureAndReferencesWithoutAnOldFileChanging()
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        var target = await WriteFixtureAsync(files, Loop, Token, openExports: true);
        await using var session = WorkspaceSession("folder-membership-witness");
        var call = files.Request(ManifestImport + $"Network\\{Command} -Station 'North ^Lab'");
        var definition = Assert.IsType<WorkspaceModuleDefinitionLocation>(await session.GetWorkspaceModuleDefinitionAsync(
            files.Request(ManifestImport + "Network\\Get-PsaObservatory^Reading"), Token));
        var signature = Assert.IsType<CommandSignatureHelp>(await session.GetEditorCommandSignatureHelpAsync(
            new(call.WorkspaceRoot, call.Caller, call.CaretOffset, call.OpenScripts), Token));
        var caller = new WorkspaceSource(files.CallerPath, "Caller.ps1", call.Caller.Text, null);
        var declaration = new WorkspaceSource(target, WorkspaceModuleHelpersTests.RelativeLeaf, WorkspaceModuleHelpersTests.Leaf, null);
        var references = Assert.IsType<WorkspaceReferences>(await session.FindWorkspaceReferencesAsync(new(files.Root, caller,
            caller.Text.IndexOf(Command, StringComparison.Ordinal), new([caller, declaration], 0, false), []), Token));
        Assert.Equal(new[] { declaration, caller }, references.Entries.Select(entry => entry.Source));
        Assert.True(await definition.DiskWitness.IsCurrentAsync(Token));
        Assert.True(await signature.SourceDiskWitness!.IsCurrentAsync(Token));
        Assert.True(await references.AnchorWitness!.IsCurrentAsync(Token));

        var added = Path.Combine(files.Root, "Public", "Summary.ps1");
        await File.WriteAllTextAsync(added, "function Get-PsaObservatorySummary { param($Hours) }", Token);
        Assert.False(await definition.DiskWitness.IsCurrentAsync(Token));
        Assert.False(await signature.SourceDiskWitness.IsCurrentAsync(Token));
        Assert.False(await references.AnchorWitness.IsCurrentAsync(Token));
        var rows = await session.CompleteEditorAsync(files.Request(ManifestImport + "Network\\Get-PsaObservatoryS^"), Token);
        Assert.Contains(rows, row => row.CompletionText == "Network\\Get-PsaObservatorySummary");
        var newDefinition = Assert.IsType<WorkspaceModuleDefinitionLocation>(await session.GetWorkspaceModuleDefinitionAsync(
            files.Request(ManifestImport + "Network\\Get-PsaObservatorySum^mary"), Token));
        Assert.Equal(added, newDefinition.Target.SourcePath);
        File.Delete(added);
        Assert.False(await newDefinition.DiskWitness.IsCurrentAsync(Token));
        Assert.Null(await session.GetWorkspaceModuleDefinitionAsync(
            files.Request(ManifestImport + "Network\\Get-PsaObservatorySum^mary"), Token));
    }

    [Theory]
    [InlineData("Get-ChildItem -Path \"$PSScriptRoot/Public/*.ps1\" -Recurse | ForEach-Object { . $_.FullName }")]
    [InlineData("Get-ChildItem -Path \"$PSScriptRoot/Public/*.ps1\" | ForEach-Object -Parallel { . $_.FullName }")]
    [InlineData("Get-ChildItem -Path \"$PSScriptRoot/Public/*.ps1\" | ForEach-Object { . $_.FullName; 'extra' }")]
    [InlineData("foreach ($part in Get-ChildItem -Path \"$PSScriptRoot/Public\" -Filter '*.ps*') { . $part.FullName }")]
    [InlineData("foreach ($part in Get-ChildItem -LiteralPath \"$PSScriptRoot/../Public\" -Filter '*.ps1') { . $part.FullName }")]
    [InlineData("function Get-ChildItem { }\n" + Loop)]
    [InlineData("foreach ($PSHOME in Get-ChildItem \"$PSScriptRoot/Public/*.ps1\") { . $PSHOME.FullName }")]
    public async Task DoesNotInferUnprovenLoaderShapeOrScope(string loader)
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        await WriteFixtureAsync(files, loader, Token);
        await using var session = WorkspaceSession("folder-loader-reject");
        await AssertNoExportAsync(session, files);
    }

    [Theory]
    [InlineData("function Get-ChildItem { throw 'Do not run' }")]
    [InlineData("function ForEach-Object { throw 'Do not run' }")]
    [InlineData("$PSDefaultParameterValues['Get-ChildItem:Recurse'] = $true")]
    [InlineData("$global:psaFullNameReads = 0; Update-TypeData -TypeName System.IO.FileInfo -MemberType ScriptProperty -MemberName FullName -Value { $global:psaFullNameReads++; throw 'Do not read this getter' } -Force")]
    public async Task LiveShadowingParameterDefaultsAndFullNameOverridesBlockStaticFolderExports(string state)
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        await WriteFixtureAsync(files, Wildcard, Token);
        await using var session = WorkspaceSession("folder-loader-live-shadow");
        await ExecuteAsync(session, state);
        await AssertNoExportAsync(session, files);
        Assert.Equal(0, session.NativeRunspace.SessionStateProxy.PSVariable.GetValue("psaFullNameReads") ?? 0);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ConflictingOrExecutableMembersDoNotYieldPartialExports(bool executable)
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        await WriteFixtureAsync(files, Loop, Token);
        var marker = Path.Combine(files.Root, "unexpected-execution");
        await File.WriteAllTextAsync(Path.Combine(files.Root, "Public", "Another.ps1"), executable
            ? $"[IO.File]::WriteAllText('{marker.Replace("'", "''", StringComparison.Ordinal)}', 'unexpected')"
            : $"function {Command} {{ }}", Token);
        await using var session = WorkspaceSession("folder-loader-no-execution");
        await AssertNoExportAsync(session, files);
        Assert.False(File.Exists(marker));
    }

    [Fact]
    public async Task LinkedFoldersAndLinkedScriptsAreNotReadAsModuleSources()
    {
        if (OperatingSystem.IsWindows()) return;
        using var files = new WorkspaceModuleCompletionTests.Files();
        await WriteFixtureAsync(files, Loop, Token);
        var folder = Path.Combine(files.Root, "Public");
        var actual = Path.Combine(files.Root, "Actual");
        Directory.Move(folder, actual);
        Directory.CreateSymbolicLink(folder, actual);
        Assert.Null(WorkspaceModuleFolderLoad.Read(folder, Token));
        Directory.Delete(folder);
        Directory.Move(actual, folder);
        File.CreateSymbolicLink(Path.Combine(folder, "Alternate.ps1"), Path.Combine(folder, "Load-Commands.ps1"));
        Assert.Null(WorkspaceModuleFolderLoad.Read(folder, Token));
    }

    [Fact]
    public async Task FolderEnumerationRejectsAnOversizedSetRatherThanUsingAPartialList()
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        await WriteFixtureAsync(files, Loop, Token);
        var folder = Path.Combine(files.Root, "Public");
        for (var index = 0; index < 48; index++)
            await File.WriteAllTextAsync(Path.Combine(folder, $"Part{index}.ps1"), $"function Invoke-PsaPart{index} {{ }}", Token);
        Assert.Null(WorkspaceModuleFolderLoad.Read(folder, Token));
    }

    internal static async Task<string> WriteFixtureAsync(WorkspaceModuleCompletionTests.Files files, string loader, CancellationToken token,
        bool openExports = false)
    {
        var path = await WorkspaceModuleHelpersTests.WriteFixtureAsync(files, token);
        var exported = openExports ? "Get-PsaObservatoryReading, Get-PsaObservatorySummary" : Command;
        await File.WriteAllTextAsync(files.ModulePath, ". \"$PSScriptRoot/Private/Get-Calibration.ps1\"\n" + loader +
            $"\nExport-ModuleMember -Function {exported} -Alias psareading", token);
        if (openExports)
        {
            var manifest = await File.ReadAllTextAsync(files.ManifestPath, token);
            await File.WriteAllTextAsync(files.ManifestPath, manifest.Replace("@('Get-PsaObservatoryReading')",
                "@('Get-PsaObservatoryReading', 'Get-PsaObservatorySummary')", StringComparison.Ordinal), token);
        }
        return path;
    }

    private static async Task AssertNoExportAsync(PowerShellSession session, WorkspaceModuleCompletionTests.Files files)
    {
        var rows = await session.CompleteEditorAsync(files.Request(ManifestImport + "Network\\^"), Token);
        Assert.DoesNotContain(rows, row => row.ToolTip.StartsWith("Exported by Network", StringComparison.Ordinal));
        Assert.Null(await session.GetWorkspaceModuleDefinitionAsync(files.Request(ManifestImport + "Network\\Get-PsaObservatory^Reading"), Token));
        var call = files.Request(ManifestImport + $"Network\\{Command} -Station 'North ^Lab'");
        Assert.Null(await session.GetEditorCommandSignatureHelpAsync(new(call.WorkspaceRoot, call.Caller, call.CaretOffset, call.OpenScripts), Token));
    }

    private static async Task<IReadOnlyList<object?>> ExecuteAsync(PowerShellSession session, string script)
    {
        var events = await session.ExecuteAsync(new(script), Token);
        ExecutionSummary? summary = null;
        await foreach (var item in events.ReadAllAsync(Token))
        {
            Assert.IsNotType<ErrorReceivedEvent>(item);
            if (item is ExecutionCompletedEvent completed) summary = completed.Summary;
        }
        return Assert.IsType<ExecutionSummary>(summary).OutputObjects;
    }

    private static PowerShellSession WorkspaceSession(string name) => new(name, objectInspection: null, preloadBundledManagement: true);
}
