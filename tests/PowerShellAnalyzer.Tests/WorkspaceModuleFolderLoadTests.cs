using System.Management.Automation;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class WorkspaceModuleFolderLoadTests
{
    private const string ManifestImport = WorkspaceModuleHelpersTests.ManifestImport;
    private const string Command = WorkspaceModuleHelpersTests.Command;
    internal const string Loop = "foreach ($part in Get-ChildItem -LiteralPath \"$PSScriptRoot/Public\" -Filter '*.ps1' -File) { . $part.FullName }";
    internal const string JoinedLoop = "foreach ($part in Get-ChildItem -LiteralPath (Join-Path $PSScriptRoot 'Public') -Filter '*.ps1' -File) { . $part.FullName }";
    internal const string RecursiveLoop = "foreach ($part in Get-ChildItem -LiteralPath \"$PSScriptRoot/Public\" -Filter '*.ps1' -File -Recurse) { . $part.FullName }";
    private const string RecursivePipeline = "Microsoft.PowerShell.Management\\Get-ChildItem -File -Recurse -Filter '*.ps1' -LiteralPath \"${PSScriptRoot}/Public\" | " +
        "Microsoft.PowerShell.Core\\ForEach-Object { . $_.FullName }";
    private const string Wildcard = "Get-ChildItem -Path \"${PSScriptRoot}/Public/*.ps1\" | ForEach-Object { . $_.FullName }";
    private const string Qualified = "Microsoft.PowerShell.Management\\Get-ChildItem $PSScriptRoot/Public -Filter *.ps1 | " +
        "Microsoft.PowerShell.Core\\ForEach-Object -Process { . $PSItem.FullName }";
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(Loop)]
    [InlineData(JoinedLoop)]
    [InlineData("Get-ChildItem -Path (Microsoft.PowerShell.Management\\Join-Path -ChildPath 'Public/*.ps1' -Path ${PSScriptRoot}) | ForEach-Object { . $_.FullName }")]
    [InlineData("Get-ChildItem (Join-Path -ChildPath 'Public/*.ps1' $PSScriptRoot) | ForEach-Object { . $_.FullName }")]
    [InlineData(Wildcard)]
    [InlineData(Qualified)]
    [InlineData("foreach ($part in (Get-ChildItem -File \"$PSScriptRoot/Public/*.ps1\")) { . $part.FullName }")]
    [InlineData("foreach ($part in @(Get-ChildItem -LiteralPath \"$PSScriptRoot/Public\" -Filter '*.ps1')) { . $part.FullName }")]
    [InlineData(RecursiveLoop)]
    [InlineData(RecursivePipeline)]
    public async Task StaticCandidatesMatchNativeImportWithoutRunningTheLoader(string loader)
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        var target = loader is RecursiveLoop or RecursivePipeline
            ? await WriteRecursiveFixtureAsync(files, loader, Token)
            : await WriteFixtureAsync(files, loader, Token);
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

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AddAndRemoveInvalidateDefinitionSignatureAndReferencesWithoutAnOldFileChanging(bool recursive)
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        var target = recursive
            ? await WriteRecursiveFixtureAsync(files, RecursiveLoop, Token, openExports: true)
            : await WriteFixtureAsync(files, Loop, Token, openExports: true);
        var destination = recursive ? Directory.CreateDirectory(Path.Combine(files.Root, "Public", "Reports", "New")).FullName
            : Path.Combine(files.Root, "Public");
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

        var added = Path.Combine(destination, "Summary.ps1");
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
    [InlineData("Get-ChildItem -LiteralPath \"$PSScriptRoot/Public\" -Filter '*.ps1' -File -Depth 2 | ForEach-Object { . $_.FullName }")]
    [InlineData("Get-ChildItem -LiteralPath \"$PSScriptRoot/Public\" -Filter '*.ps1' -File -Recurse -FollowSymlink | ForEach-Object { . $_.FullName }")]
    [InlineData("Get-ChildItem -LiteralPath \"$PSScriptRoot/Public\" -Filter '*.ps1' -Recurse | ForEach-Object { . $_.FullName }")]
    [InlineData("Get-ChildItem -LiteralPath \"$PSScriptRoot/Public\" -Filter '*.ps1' -File -Recurse -Force | ForEach-Object { . $_.FullName }")]
    [InlineData("Get-ChildItem -Path \"$PSScriptRoot/Public/*.ps1\" | ForEach-Object -Parallel { . $_.FullName }")]
    [InlineData("Get-ChildItem -Path \"$PSScriptRoot/Public/*.ps1\" | ForEach-Object { . $_.FullName; 'extra' }")]
    [InlineData("foreach ($part in Get-ChildItem -Path \"$PSScriptRoot/Public\" -Filter '*.ps*') { . $part.FullName }")]
    [InlineData("foreach ($part in Get-ChildItem -LiteralPath \"$PSScriptRoot/../Public\" -Filter '*.ps1') { . $part.FullName }")]
    [InlineData("function Get-ChildItem { }\n" + Loop)]
    [InlineData("function Join-Path { throw 'do not run' }\n" + JoinedLoop)]
    [InlineData("Get-ChildItem (Join-Path $PSScriptRoot 'Public/*.ps1' -Resolve) | ForEach-Object { . $_.FullName }")]
    [InlineData("Get-ChildItem (Join-Path $PSScriptRoot ('Public/' + '*.ps1')) | ForEach-Object { . $_.FullName }")]
    [InlineData("Get-ChildItem (Join-Path $PSScriptRoot '../Public/*.ps1') | ForEach-Object { . $_.FullName }")]
    [InlineData("Get-ChildItem (Join-Path $PSScriptRoot '/Public/*.ps1') | ForEach-Object { . $_.FullName }")]
    [InlineData("Get-ChildItem (Join-Path $PSScriptRoot 'Public' '*.ps1') | ForEach-Object { . $_.FullName }")]
    [InlineData("Get-ChildItem (Join-Path $PSScriptRoot 'Public/*.ps1' | Write-Output) | ForEach-Object { . $_.FullName }")]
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
    [InlineData("function Join-Path { throw 'Do not run' }")]
    [InlineData("Set-Alias Join-Path Write-Output")]
    [InlineData("$PSDefaultParameterValues['Join-Path:Resolve'] = $true")]
    [InlineData("Set-Location Env:")]
    public async Task JoinedPathsRecheckLiveBindingsBeforeAcceptingPreviouslyShownItems(string state)
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        await WriteJoinedFixtureAsync(files, Token);
        await using var session = WorkspaceSession("joined-loader-live-shadow");
        var rows = await session.CompleteEditorAsync(files.Request(ManifestImport + $"Network\\{Command} -Station No^"), Token);
        var row = Assert.Single(rows, item => item.CompletionText == "'North Lab'");
        Assert.True(await row.SourceDiskWitness!.IsCurrentAsync(Token));
        await ExecuteAsync(session, state);
        Assert.False(await row.SourceDiskWitness.IsCurrentAsync(Token));
        await AssertNoExportAsync(session, files);
    }

    [Theory]
    [InlineData("[Lab]")]
    [InlineData("`Lab")]
    public async Task JoinedFileSystemPathsDoNotTreatPowerShellPatternsAsLiteralRoots(string pathSuffix)
    {
        using var files = new WorkspaceModuleCompletionTests.Files(pathSuffix);
        await WriteFixtureAsync(files, JoinedLoop, Token);
        await using var session = WorkspaceSession("joined-loader-pattern-path");
        await AssertNoExportAsync(session, files);

        // Remove enumeration so a dot-sourced helper is the only join to verify.
        await File.WriteAllTextAsync(files.ModulePath, ". (Join-Path $PSScriptRoot 'Public/Load-Commands.ps1')", Token);
        await AssertNoExportAsync(session, files);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ConflictingOrExecutableRecursiveMembersDoNotYieldPartialExports(bool executable)
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        await WriteRecursiveFixtureAsync(files, RecursiveLoop, Token);
        var marker = Path.Combine(files.Root, "unexpected-execution");
        var subfolder = Directory.CreateDirectory(Path.Combine(files.Root, "Public", "Alternate"));
        await File.WriteAllTextAsync(Path.Combine(subfolder.FullName, "Another.ps1"), executable
            ? $"[IO.File]::WriteAllText('{marker.Replace("'", "''", StringComparison.Ordinal)}', 'unexpected')"
            : $"function {Command} {{ }}", Token);
        await using var session = WorkspaceSession("folder-loader-no-execution");
        await AssertNoExportAsync(session, files);
        Assert.False(File.Exists(marker));
    }

    [Fact]
    public async Task RecursiveSnapshotRejectsDirectoryLinksAndDepthOverflow()
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        await WriteRecursiveFixtureAsync(files, RecursiveLoop, Token);
        var folder = Path.Combine(files.Root, "Public");
        if (!OperatingSystem.IsWindows())
        {
            var alias = Path.Combine(folder, "NestedAlias");
            Directory.CreateSymbolicLink(alias, Path.Combine(folder, "Commands"));
            Assert.Null(WorkspaceModuleFolderLoad.Read(folder, Token, recursive: true));
            Directory.Delete(alias);
        }
        var current = folder;
        for (var depth = 0; depth < 9; depth++)
            current = Directory.CreateDirectory(Path.Combine(current, "Sub")).FullName;
        Assert.Null(WorkspaceModuleFolderLoad.Read(folder, Token, recursive: true));
    }

    [Fact]
    public async Task HiddenRecursiveTreesAreOmittedByBothStaticAndNativeEnumeration()
    {
        if (OperatingSystem.IsWindows()) return; // The fixture uses Unix dot-directory visibility.
        using var files = new WorkspaceModuleCompletionTests.Files();
        var target = await WriteRecursiveFixtureAsync(files, RecursiveLoop, Token);
        var folder = Path.Combine(files.Root, "Public");
        var hidden = Directory.CreateDirectory(Path.Combine(folder, ".hidden"));
        await File.WriteAllTextAsync(Path.Combine(hidden.FullName, "DoNotLoad.ps1"), "throw 'hidden file was loaded'", Token);
        var snapshot = Assert.IsType<WorkspaceModuleFolderLoad.Snapshot>(WorkspaceModuleFolderLoad.Read(folder, Token, recursive: true));
        Assert.Contains(target, snapshot.Files);
        Assert.Equal(2, snapshot.Files.Length);
        await using var session = WorkspaceSession("recursive-folder-hidden");
        var native = await ExecuteAsync(session, $"(Get-ChildItem -LiteralPath '{folder.Replace("'", "''", StringComparison.Ordinal)}' -Filter '*.ps1' -File -Recurse).FullName");
        Assert.Equal(snapshot.Files, native.Cast<string>().Order(StringComparer.Ordinal));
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

    internal static async Task<string> WriteJoinedFixtureAsync(WorkspaceModuleCompletionTests.Files files, CancellationToken token)
    {
        var target = await WriteFixtureAsync(files, JoinedLoop, token);
        var source = await File.ReadAllTextAsync(files.ModulePath, token);
        await File.WriteAllTextAsync(files.ModulePath, source.Replace(". \"$PSScriptRoot/Private/Get-Calibration.ps1\"",
            ". (Join-Path -Path $PSScriptRoot -ChildPath 'Private/Get-Calibration.ps1')", StringComparison.Ordinal), token);
        return target;
    }

    internal static async Task<string> WriteRecursiveFixtureAsync(WorkspaceModuleCompletionTests.Files files, string loader,
        CancellationToken token, bool openExports = false)
    {
        var target = await WriteFixtureAsync(files, loader, token, openExports);
        File.Delete(Path.Combine(files.Root, "Public", "Load-Commands.ps1"));
        var aliases = Directory.CreateDirectory(Path.Combine(files.Root, "Public", "Aliases"));
        await File.WriteAllTextAsync(Path.Combine(aliases.FullName, "Reading.ps1"), "Set-Alias psareading Get-PsaObservatoryReading", token);
        return target;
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
