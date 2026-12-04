using System.Management.Automation;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class WorkspaceModuleJoinedImportsTests
{
    internal const string JoinedImport = "Import-Module (Join-Path $PSScriptRoot 'Network.psd1')\n";
    internal const string QualifiedImport = "Microsoft.PowerShell.Core\\Import-Module -Name " +
        "(Microsoft.PowerShell.Management\\Join-Path -ChildPath 'Network.psd1' -Path ${PSScriptRoot}) -Force\n";
    internal const string AssignedJoin = "$modulePath = Join-Path $PSScriptRoot 'Network.psd1'\nImport-Module -Name $modulePath\n";
    private const string AssignedRootPath = "$modulePath = \"${PSScriptRoot}/Network.psd1\"\nImport-Module $modulePath\n";
    private const string Command = WorkspaceModuleHelpersTests.Command;
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(JoinedImport, "Network")]
    [InlineData(QualifiedImport, "Network")]
    [InlineData("Import-Module (Join-Path $PSScriptRoot 'Route.psm1')\n", "Route")]
    [InlineData(JoinedImport, "Network", "wrapper")]
    [InlineData("Import-Module \"$PSScriptRoot/Network.psd1\"\n", "Network", "nested wrapper")]
    [InlineData(JoinedImport, "Network", "import in wrapper")]
    [InlineData("Import-Module './Network.psd1'\n", "Network", "literal arguments")]
    [InlineData(AssignedJoin, "Network")]
    [InlineData(AssignedJoin, "Network", "wrapper")]
    [InlineData(AssignedJoin, "Network", "import in wrapper")]
    [InlineData(AssignedRootPath, "Network", "nested wrapper")]
    [InlineData("$modulePath = (Microsoft.PowerShell.Management\\Join-Path -Path ${PSScriptRoot} -ChildPath 'Route.psm1')\nImport-Module $modulePath\n", "Route")]
    [InlineData("$modulePath = './Network.psd1'\nImport-Module $modulePath\n", "Network", "literal arguments")]
    public async Task EditorProvesTheExactModuleSourceAndPowerShellAgreesOnExecution(string import, string module, string? layout = null)
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        var leaf = await WorkspaceModuleHelpersTests.WriteFixtureAsync(files, Token);
        await using var session = WorkspaceSession("joined-caller-imports");
        var relative = layout == "literal arguments";
        if (relative) await WorkspaceScriptModuleRequirementsTests.SetLocationAsync(session, files.Root);
        string Caller(string call)
        {
            var invoke = $"{module}\\{call}";
            return (layout == "import in wrapper" ? "" : import) + (layout switch
            {
                "wrapper" => $"function Invoke-Survey {{\n    {invoke}\n}}\nInvoke-Survey",
                "nested wrapper" => $"function Invoke-Survey {{\n    function Invoke-SurveyCore {{\n        {invoke}\n    }}\n" +
                    "    Invoke-SurveyCore\n}\nInvoke-Survey",
                "import in wrapper" => $"function Invoke-Survey {{\n    {import}    function Invoke-SurveyCore {{\n        {invoke}\n    }}\n" +
                    "    Invoke-SurveyCore\n}\nInvoke-Survey",
                "literal arguments" => $"function Invoke-Survey {{\n    param([string]$Label)\n    {invoke}\n}}\nInvoke-Survey -Label 'North Lab'",
                _ => invoke
            });
        }
        var items = await session.CompleteEditorAsync(files.Request(Caller(layout is null ? "^" : "Get-Psa^")), Token);
        if (layout is not null)
        {
            Assert.Contains(items, item => item.CompletionText == $"{module}\\{Command}");
        }
        else
        {
            Assert.Equal([$"{module}\\{Command}", $"{module}\\psareading"], items
                .Where(item => item.ToolTip.StartsWith($"Exported by {module}", StringComparison.Ordinal))
                .Select(item => item.CompletionText).Order(StringComparer.OrdinalIgnoreCase));
        }
        var row = Assert.Single(await session.CompleteEditorAsync(files.Request(Caller(Command + " -Station 'North^'")), Token),
            item => item.CompletionText == "'North Lab'");
        var call = files.Request(Caller(Command + " -Station 'North ^Lab'"));
        var signature = Assert.IsType<CommandSignatureHelp>(await GetSignatureAsync(session, call));
        var definition = Assert.IsType<WorkspaceModuleDefinitionLocation>(await session.GetWorkspaceModuleDefinitionAsync(
            files.Request(Caller("psa^reading")), Token));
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

        await File.WriteAllTextAsync(files.CallerPath, Caller("psareading -Station 'North Lab'"), Token);
        var escaped = files.CallerPath.Replace("'", "''", StringComparison.Ordinal);
        var directory = (relative ? files.Root : Path.GetTempPath()).Replace("'", "''", StringComparison.Ordinal);
        var native = await ExecuteAsync(session, $"Set-Location -LiteralPath '{directory}'; & '{escaped}'");
        Assert.Equal("corrected", Assert.Single(native));
    }

    [Theory]
    [InlineData("if ($true) { " + JoinedImport + " }\n", "Invoke-Survey")]
    [InlineData(JoinedImport + "Remove-Module Network\n", "Invoke-Survey")]
    [InlineData(JoinedImport, "& 'Invoke-Survey'")]
    [InlineData(JoinedImport, "Invoke-Survey (Get-RuntimeValue)")]
    [InlineData(JoinedImport, "Invoke-Survey\nRemove-Module Network\nInvoke-Survey")]
    [InlineData("", "Invoke-Survey\n" + JoinedImport)]
    public async Task InheritedRuntimeImportsRequireAProvenDirectCaller(string before, string after)
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        await WorkspaceModuleHelpersTests.WriteFixtureAsync(files, Token);
        await using var session = WorkspaceSession("unproven-wrapper-import");
        var declaration = before + $"function Invoke-Survey {{\n    Network\\{Command} -Station 'North ^Lab'\n}}\n" + after;
        Assert.Null(await GetSignatureAsync(session, files.Request(declaration)));
        Assert.Null(await session.GetWorkspaceModuleDefinitionAsync(files.Request(
            declaration.Replace(Command, "Get-PsaObservatory^Reading", StringComparison.Ordinal).Replace("North ^Lab", "North Lab", StringComparison.Ordinal)), Token));
        Assert.Empty(session.NativeRunspace.SessionStateProxy.InvokeCommand.GetCommands(Command, CommandTypes.Function, false));
    }

    [Theory]
    [InlineData("Set-Alias Invoke-Survey Write-Output")]
    [InlineData("function Get-PsaObservatoryReading { param($RuntimeOnly) }")]
    public async Task InheritedCandidateRetiresWhenALiveBindingChanges(string mutation)
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        await WorkspaceModuleHelpersTests.WriteFixtureAsync(files, Token);
        await using var session = WorkspaceSession("wrapper-alias-witness");
        var call = JoinedImport + $"function Invoke-Survey {{\n    {Command} -Station 'North^'\n}}\nInvoke-Survey";
        var request = files.Request(call);
        var candidate = Assert.Single(await session.CompleteEditorAsync(request, Token), item => item.CompletionText == "'North Lab'");
        Assert.True(await candidate.SourceDiskWitness!.IsCurrentAsync(Token));

        await ExecuteAsync(session, mutation);
        Assert.False(await candidate.SourceDiskWitness.IsCurrentAsync(Token));
        Assert.DoesNotContain(await session.CompleteEditorAsync(request, Token), item => item.CompletionText == "'North Lab'");
        Assert.Null((await GetSignatureAsync(session, request))?.SourceFileName);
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

    [Theory]
    [InlineData("$modulePath = './Route.psm1'\n" + AssignedJoin)]
    [InlineData("$modulePath = Join-Path $PSScriptRoot 'Network.psd1' -Resolve\nImport-Module $modulePath\n")]
    [InlineData("$modulePath = Join-Path $PSScriptRoot $name\nImport-Module $modulePath\n")]
    [InlineData("$modulePath = \"$PSScriptRoot/$name.psd1\"\nImport-Module $modulePath\n")]
    [InlineData("$script:modulePath = \"$PSScriptRoot/Network.psd1\"\nImport-Module $script:modulePath\n")]
    [InlineData("$modulePath = \"$PSScriptRoot/Network.psd1\"\n$modulePath += 'x'\nImport-Module $modulePath\n")]
    [InlineData("if ($true) { $modulePath = \"$PSScriptRoot/Network.psd1\" }; Import-Module $modulePath\n")]
    [InlineData("Import-Module $modulePath\n$modulePath = \"$PSScriptRoot/Network.psd1\"\n")]
    [InlineData("function Join-Path { throw 'not stock' }\n" + AssignedJoin)]
    public async Task RejectsAnUnprovenAssignedModulePath(string import)
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        await WorkspaceModuleHelpersTests.WriteFixtureAsync(files, Token);
        await using var session = WorkspaceSession("unproven-assigned-module-path");
        await AssertNoStaticSourceAsync(session, files, import);
    }

    [Theory]
    [InlineData("$modulePath = 'another.psm1'")]
    [InlineData("Set-Alias Join-Path Write-Output")]
    [InlineData("$PSDefaultParameterValues['Join-Path:Resolve'] = $true")]
    [InlineData("Set-Location Env:")]
    public async Task AChangedLiveAssignedPathBindingRetiresAllOfferedMetadata(string mutation)
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        await WorkspaceModuleHelpersTests.WriteFixtureAsync(files, Token);
        await using var session = WorkspaceSession("assigned-path-witnesses");
        var call = AssignedJoin + $"Network\\{Command}";
        var item = Assert.Single(await session.CompleteEditorAsync(files.Request(call + " -Station 'North^'"), Token),
            row => row.CompletionText == "'North Lab'");
        var signature = Assert.IsType<CommandSignatureHelp>(await GetSignatureAsync(session, files.Request(call + " -Station 'North ^Lab'")));
        var definition = Assert.IsType<WorkspaceModuleDefinitionLocation>(await session.GetWorkspaceModuleDefinitionAsync(
            files.Request(AssignedJoin + "Network\\Get-PsaObservatory^Reading"), Token));
        var witnesses = new[] { item.SourceDiskWitness!, signature.SourceDiskWitness!, definition.DiskWitness };
        foreach (var witness in witnesses) Assert.True(await witness.IsCurrentAsync(Token));
        await ExecuteAsync(session, mutation);
        foreach (var witness in witnesses) Assert.False(await witness.IsCurrentAsync(Token));
        await AssertNoStaticSourceAsync(session, files, AssignedJoin);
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
