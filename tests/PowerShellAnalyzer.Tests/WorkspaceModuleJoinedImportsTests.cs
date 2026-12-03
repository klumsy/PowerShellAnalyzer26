using System.Management.Automation;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class WorkspaceModuleJoinedImportsTests
{
    internal const string JoinedImport = "Import-Module (Join-Path $PSScriptRoot 'Network.psd1')\n";
    internal const string QualifiedImport = "Microsoft.PowerShell.Core\\Import-Module -Name " +
        "(Microsoft.PowerShell.Management\\Join-Path -ChildPath 'Network.psd1' -Path ${PSScriptRoot}) -Force\n";
    private const string Command = WorkspaceModuleHelpersTests.Command;
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(JoinedImport, "Network")]
    [InlineData(QualifiedImport, "Network")]
    [InlineData("Import-Module (Join-Path $PSScriptRoot 'Route.psm1')\n", "Route")]
    public async Task EditorProvesTheExactModuleSourceAndPowerShellAgreesOnExecution(string import, string module)
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        var leaf = await WorkspaceModuleHelpersTests.WriteFixtureAsync(files, Token);
        await using var session = WorkspaceSession("joined-caller-imports");
        var prefix = import + $"{module}\\";
        var items = await session.CompleteEditorAsync(files.Request(prefix + "^"), Token);
        Assert.Equal([$"{module}\\{Command}", $"{module}\\psareading"], items
            .Where(item => item.ToolTip.StartsWith($"Exported by {module}", StringComparison.Ordinal))
            .Select(item => item.CompletionText).Order(StringComparer.OrdinalIgnoreCase));
        var row = Assert.Single(await session.CompleteEditorAsync(files.Request(prefix + Command + " -Station 'North^'"), Token),
            item => item.CompletionText == "'North Lab'");
        var call = files.Request(prefix + Command + " -Station 'North ^Lab'");
        var signature = Assert.IsType<CommandSignatureHelp>(await GetSignatureAsync(session, call));
        var definition = Assert.IsType<WorkspaceModuleDefinitionLocation>(await session.GetWorkspaceModuleDefinitionAsync(
            files.Request(prefix + "psa^reading"), Token));
        Assert.Equal(WorkspaceModuleHelpersTests.RelativeLeaf, signature.SourceFileName);
        Assert.Equal(leaf, definition.Target.SourcePath);
        Assert.Equal(Command, definition.Name);
        Assert.True(await row.SourceDiskWitness!.IsCurrentAsync(Token));
        Assert.Empty(session.NativeRunspace.SessionStateProxy.InvokeCommand.GetCommands(Command, CommandTypes.Function, false));

        var caller = new WorkspaceSource(files.CallerPath, "Caller.ps1", call.Caller.Text, null);
        var declaration = new WorkspaceSource(leaf, WorkspaceModuleHelpersTests.RelativeLeaf, WorkspaceModuleHelpersTests.Leaf, null);
        var references = Assert.IsType<WorkspaceReferences>(await session.FindWorkspaceReferencesAsync(new(files.Root, caller,
            caller.Text.IndexOf(Command, StringComparison.Ordinal), new([caller, declaration], 0, false), []), Token));
        Assert.Equal(new[] { declaration, caller }, references.Entries.Select(entry => entry.Source));

        await File.WriteAllTextAsync(files.CallerPath, import + $"{module}\\psareading -Station 'North Lab'", Token);
        var escaped = files.CallerPath.Replace("'", "''", StringComparison.Ordinal);
        var native = await ExecuteAsync(session, $"Set-Location -LiteralPath '{Path.GetTempPath().Replace("'", "''", StringComparison.Ordinal)}'; & '{escaped}'");
        Assert.Equal("corrected", Assert.Single(native));
    }

    [Theory]
    [InlineData("function Join-Path { throw 'do not run' }\n" + JoinedImport)]
    [InlineData("function script:Join-Path { throw 'do not run' }\n" + JoinedImport)]
    [InlineData("param($PSScriptRoot)\n" + JoinedImport)]
    [InlineData("$PSScriptRoot = 'other'\n" + JoinedImport)]
    [InlineData("if ($true) { Import-Module (Join-Path $PSScriptRoot 'Network.psd1') }\n")]
    [InlineData("Import-Module (Join-Path $PSScriptRoot 'Network.psd1' -Resolve)\n")]
    [InlineData("Import-Module (Join-Path $PSScriptRoot '../Network.psd1')\n")]
    [InlineData("Import-Module (Join-Path $PSScriptRoot (Get-ModuleName))\n")]
    public async Task UnprovenImportsNeverOfferStaticModuleMetadata(string import)
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        await WorkspaceModuleHelpersTests.WriteFixtureAsync(files, Token);
        await using var session = WorkspaceSession("unproven-joined-import");
        await AssertNoStaticSourceAsync(session, files, import);
    }

    [Theory]
    [InlineData("function Join-Path { throw 'do not run' }")]
    [InlineData("Set-Alias Join-Path Write-Output")]
    [InlineData("$PSDefaultParameterValues['Join-Path:Resolve'] = $true")]
    [InlineData("Set-Location Env:")]
    public async Task ChangingLiveJoinDependenciesRetiresCompletionSignatureAndSourceNavigation(string mutation)
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        await WorkspaceModuleHelpersTests.WriteFixtureAsync(files, Token);
        await using var session = WorkspaceSession("stale-joined-import");
        var call = JoinedImport + $"Network\\{Command}";
        var completion = Assert.Single(await session.CompleteEditorAsync(files.Request(call + " -Station 'North^'"), Token),
            item => item.CompletionText == "'North Lab'");
        var signature = Assert.IsType<CommandSignatureHelp>(await GetSignatureAsync(session, files.Request(call + " -Station 'North ^Lab'")));
        var definition = Assert.IsType<WorkspaceModuleDefinitionLocation>(await session.GetWorkspaceModuleDefinitionAsync(
            files.Request(JoinedImport + "Network\\Get-PsaObservatory^Reading"), Token));
        var witnesses = new[] { completion.SourceDiskWitness!, signature.SourceDiskWitness!, definition.DiskWitness };
        foreach (var witness in witnesses) Assert.True(await witness.IsCurrentAsync(Token));

        await ExecuteAsync(session, mutation);
        foreach (var witness in witnesses) Assert.False(await witness.IsCurrentAsync(Token));
        await AssertNoStaticSourceAsync(session, files, JoinedImport);
    }

    private static async Task AssertNoStaticSourceAsync(PowerShellSession session, WorkspaceModuleCompletionTests.Files files, string import)
    {
        var call = import + $"Network\\{Command}";
        var items = await session.CompleteEditorAsync(files.Request(call + " -Station 'North^'"), Token);
        Assert.DoesNotContain(items, item => item.CompletionText == "'North Lab'");
        Assert.Null(await GetSignatureAsync(session, files.Request(call + " -Station 'North ^Lab'")));
        Assert.Null(await session.GetWorkspaceModuleDefinitionAsync(files.Request(import + "Network\\Get-PsaObservatory^Reading"), Token));
        Assert.Empty(session.NativeRunspace.SessionStateProxy.InvokeCommand.GetCommands(Command, CommandTypes.Function, false));
    }

    private static Task<CommandSignatureHelp?> GetSignatureAsync(PowerShellSession session, WorkspaceCompletionRequest request) =>
        session.GetEditorCommandSignatureHelpAsync(new(request.WorkspaceRoot, request.Caller, request.CaretOffset, request.OpenScripts), Token);

    private static PowerShellSession WorkspaceSession(string name) => new(name, null, preloadBundledManagement: true);

    private static async Task<IReadOnlyList<object?>> ExecuteAsync(PowerShellSession session, string script)
    {
        var execution = await session.ExecuteAsync(new(script), Token);
        ExecutionSummary? summary = null;
        await foreach (var item in execution.ReadAllAsync(Token))
        {
            Assert.IsNotType<ErrorReceivedEvent>(item);
            if (item is ExecutionCompletedEvent completed) summary = completed.Summary;
        }
        return Assert.IsType<ExecutionSummary>(summary).OutputObjects;
    }
}
