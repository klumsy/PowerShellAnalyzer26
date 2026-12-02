using System.Management.Automation;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class WorkspaceModuleRequirementsTests
{
    internal const string Import = "Import-Module \"$PSScriptRoot/Network.psd1\"\n";
    internal const string Module = "SurveyTelemetry";
    internal const string Command = "Get-PsaRequiredCheckpoint";
    internal const string SourcePath = "Core/SurveyTelemetry.psm1";
    internal const string ManifestPath = "Core/SurveyTelemetry.psd1";
    internal const string ModuleSource = """
        function Get-PsaRequiredCheckpoint {
            [CmdletBinding()]
            param([ValidateSet('North Lab', 'South Lab')][string]$Station)
            $Station
        }
        Set-Alias checkPsaStation Get-PsaRequiredCheckpoint
        Export-ModuleMember -Function Get-PsaRequiredCheckpoint -Alias checkPsaStation
        """;
    private const string ModuleGuid = "bd6214bf-c216-4750-9eae-0ee114949edc";
    private const string ModuleManifest = """
        @{
            RootModule = 'SurveyTelemetry.psm1'
            ModuleVersion = '1.2.0'
            GUID = 'bd6214bf-c216-4750-9eae-0ee114949edc'
            FunctionsToExport = @('Get-PsaRequiredCheckpoint')
            AliasesToExport = @('checkPsaStation')
        }
        """;
    private const string Exact = "@{ ModuleName = './Core/SurveyTelemetry.psd1'; RequiredVersion = '1.2.0'; GUID = '" + ModuleGuid + "' }";
    private const string Range = "@{ ModuleName = './Core/SurveyTelemetry.psd1'; ModuleVersion = '1.1.0'; MaximumVersion = '1.2.0' }";
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(Exact, true)]
    [InlineData(Range, false)]
    [InlineData("@{ ModuleName = './Core/SurveyTelemetry.psd1'; ModuleVersion = '1.1.0' }", false)]
    [InlineData("@{ ModuleName = './Core/SurveyTelemetry.psd1'; MaximumVersion = '1.2.0' }", false)]
    [InlineData("'./Core/SurveyTelemetry.psd1'", false)]
    [InlineData("'Core/SurveyTelemetry.psd1'", false)]
    [InlineData("'./Core/SurveyTelemetry.psm1'", false)]
    public async Task DependencyOffersOwnExportsAndExactSourceInAgreementWithPowerShell(string requirement, bool usingStatement)
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        var source = await WriteFixtureAsync(files, Token, requirement);
        var import = usingStatement ? "using module './Network.psd1'\n" : Import;
        await using var session = new PowerShellSession("required-modules");
        var rows = await session.CompleteEditorAsync(files.Request(import + Module + "\\^"), Token);
        Assert.Equal([Module + "\\checkPsaStation", Module + "\\" + Command], rows
            .Where(row => row.ToolTip.Contains(SourcePath, StringComparison.Ordinal)).Select(row => row.CompletionText).Order(StringComparer.OrdinalIgnoreCase));
        rows = await session.CompleteEditorAsync(files.Request(import + "Network\\Get-PsaRequired^"), Token);
        Assert.DoesNotContain(rows, row => row.CompletionText == "Network\\" + Command);
        rows = await session.CompleteEditorAsync(files.Request(import + "Get-PsaRequired^"), Token);
        Assert.Contains(rows, row => row.CompletionText == Command);
        rows = await session.CompleteEditorAsync(files.Request(import + $"{Module}\\{Command} -Station 'North^'"), Token);
        Assert.Contains(rows, row => row.CompletionText == "'North Lab'");
        var request = files.Request(import + $"{Module}\\{Command} -Station 'North ^Lab'");
        var card = Assert.IsType<CommandSignatureHelp>(await SignatureAsync(session, request));
        Assert.Equal((SourcePath, Module), (card.SourceFileName, card.ModuleName));
        var location = Assert.IsType<WorkspaceModuleDefinitionLocation>(await session.GetWorkspaceModuleDefinitionAsync(
            files.Request(import + $"{Module}\\checkPsa^Station"), Token));
        Assert.Equal((source, Command, Module), (location.Target.SourcePath, location.Name, location.ModuleName));
        Assert.Empty(session.NativeRunspace.SessionStateProxy.InvokeCommand.GetCommands(Command, CommandTypes.Function, false));

        var manifest = Escape(files.ManifestPath);
        var actual = await ExecuteAsync(session, $"(Import-Module '{manifest}' -PassThru -ErrorAction Stop).ExportedCommands.Keys; " +
            $"{Module}\\checkPsaStation -Station 'South Lab'; {Command} -Station 'North Lab'");
        Assert.Equal(["Get-PsaParentSurvey", "South Lab", "North Lab"], actual);
    }

    [Theory]
    [InlineData("@{ ModuleName = './Core/SurveyTelemetry.psd1'; RequiredVersion = '1.2.1' }")]
    [InlineData("@{ ModuleName = './Core/SurveyTelemetry.psd1'; MaximumVersion = '1.1' }")]
    [InlineData("@{ ModuleName = './Core/SurveyTelemetry.psd1'; RequiredVersion = '1.2.0'; GUID = 'd2efb3e9-a012-454d-a103-539112883596' }")]
    [InlineData("@{ ModuleName = './Core/SurveyTelemetry.psd1'; RequiredVersion = '1.2.0'; ModuleVersion = '1.0' }")]
    [InlineData("'SurveyTelemetry'")]
    [InlineData("'./Missing/SurveyTelemetry.psd1'")]
    [InlineData("'../SurveyTelemetry.psd1'")]
    [InlineData("'./Core/Survey*.psd1'")]
    [InlineData("'./Core/SurveyTelemetry.psd1', './Core/SurveyTelemetry.psd1'")]
    public async Task UnprovenRequirementsNeverExposeDependentOrParentStaticCommands(string requirement)
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        await WriteFixtureAsync(files, Token, requirement);
        await using var session = new PowerShellSession("unproven-module-requirements");
        await AssertNoStaticAsync(session, files);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AllWitnessesIncludeATransitiveDependencyAndItsDraftVersion(bool alsoDirect)
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        var leaf = await WriteFixtureAsync(files, Token, "'./Bridge/Bridge.psd1'" +
            (alsoDirect ? ", './Core/SurveyTelemetry.psd1'" : string.Empty));
        var bridge = Path.Combine(Directory.CreateDirectory(Path.Combine(files.Root, "Bridge")).FullName, "Bridge.psd1");
        await File.WriteAllTextAsync(bridge,
            "@{ ModuleVersion = '1.0.0'; RequiredModules = @(@{ ModuleName = '../Core/SurveyTelemetry.psd1'; RequiredVersion = '1.2.0' }) }", Token);
        var caller = files.Request(Import + $"{Module}\\{Command} -Station 'North ^Lab'");
        await using var session = new PowerShellSession("transitive-module-requirements");
        var card = Assert.IsType<CommandSignatureHelp>(await SignatureAsync(session, caller));
        var candidates = await session.CompleteEditorAsync(files.Request(Import + Module + "\\Get-PsaRequired^"), Token);
        var completion = Assert.Single(candidates, row => row.CompletionText == Module + "\\" + Command);
        var call = new WorkspaceSource(files.CallerPath, "Caller.ps1", caller.Caller.Text, null);
        var declaration = new WorkspaceSource(leaf, SourcePath, ModuleSource, null);
        var references = Assert.IsType<WorkspaceReferences>(await session.FindWorkspaceReferencesAsync(new(files.Root, call,
            call.Text.IndexOf(Command, StringComparison.Ordinal), new([call, declaration], 0, false), []), Token));
        Assert.Equal(new[] { declaration, call }, references.Entries.Select(entry => entry.Source));
        await using var native = new PowerShellSession("native-manifest-closure");
        Assert.Equal(["North Lab"], await ExecuteAsync(native,
            $"Import-Module '{Escape(files.ManifestPath)}' -ErrorAction Stop; {Module}\\{Command} -Station 'North Lab'"));

        var manifest = Path.Combine(files.Root, ManifestPath);
        var original = await File.ReadAllTextAsync(manifest, Token);
        var badVersion = original.Replace("1.2.0", "1.2.1", StringComparison.Ordinal);
        var draft = caller with { OpenScripts = [new(manifest, badVersion, 2)] };
        Assert.Null(await SignatureAsync(session, draft));
        Assert.True(await card.SourceDiskWitness!.IsCurrentAsync(Token));
        Assert.True(await completion.SourceDiskWitness!.IsCurrentAsync(Token));
        Assert.True(await references.AnchorWitness!.IsCurrentAsync(Token));
        await File.WriteAllTextAsync(manifest, badVersion, Token);
        Assert.False(await card.SourceDiskWitness.IsCurrentAsync(Token));
        Assert.False(await completion.SourceDiskWitness.IsCurrentAsync(Token));
        Assert.False(await references.AnchorWitness.IsCurrentAsync(Token));
        await AssertNoStaticAsync(session, files);
    }

    [Theory]
    [InlineData("cycle")]
    [InlineData("loader shadow")]
    [InlineData("loaded namesake")]
    [InlineData("two local paths")]
    [InlineData("dynamic defaults")]
    public async Task AmbiguousGraphsAreRejectedWithoutRunningADependencyLoader(string change)
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        var leaf = await WriteFixtureAsync(files, Token);
        await using var session = new PowerShellSession("ambiguous-module-requirements");
        if (change == "cycle")
            await File.WriteAllTextAsync(Path.Combine(files.Root, ManifestPath), ModuleManifest.Replace(
                "RootModule =", "RequiredModules = @('../Network.psd1')\n    RootModule =", StringComparison.Ordinal), Token);
        else if (change == "loader shadow")
            await File.WriteAllTextAsync(leaf, "function Import-Module { throw 'Do not run' }\nfunction Get-PsaRequiredCheckpoint { }", Token);
        else if (change == "dynamic defaults")
            await ExecuteAsync(session, "$global:psaModuleDefaults = 0; " +
                "$PSDefaultParameterValues['Get-Module:Name'] = { $global:psaModuleDefaults++; throw 'Do not run' }");
        else
        {
            var alternate = Path.Combine(Directory.CreateDirectory(Path.Combine(files.Root, "Other")).FullName, Module + ".psm1");
            await File.WriteAllTextAsync(alternate, "function Get-PsaAlternate { 'alternate' }", Token);
            if (change == "loaded namesake")
                Assert.Empty(await ExecuteAsync(session, $"Import-Module '{Escape(alternate)}' -ErrorAction Stop"));
            else
            {
                var parent = await File.ReadAllTextAsync(files.ManifestPath, Token);
                await File.WriteAllTextAsync(files.ManifestPath, parent.Replace(Exact,
                    Exact + ", './Other/SurveyTelemetry.psm1'", StringComparison.Ordinal), Token);
            }
        }
        if (change == "loader shadow")
            await File.WriteAllTextAsync(Path.Combine(files.Root, ManifestPath), ModuleManifest.Replace(
                "@('Get-PsaRequiredCheckpoint')", "@('*')", StringComparison.Ordinal), Token);
        await AssertNoStaticAsync(session, files);
        if (change == "dynamic defaults")
            Assert.Equal(0, session.NativeRunspace.SessionStateProxy.PSVariable.GetValue("psaModuleDefaults"));
    }

    internal static async Task<string> WriteFixtureAsync(WorkspaceModuleCompletionTests.Files files, CancellationToken token,
        string requirement = Exact)
    {
        Directory.CreateDirectory(Path.Combine(files.Root, "Core"));
        var path = Path.Combine(files.Root, SourcePath);
        await File.WriteAllTextAsync(path, ModuleSource, token);
        await File.WriteAllTextAsync(Path.Combine(files.Root, ManifestPath), ModuleManifest, token);
        await File.WriteAllTextAsync(files.ModulePath, "function Get-PsaParentSurvey { 'parent' }", token);
        await File.WriteAllTextAsync(files.ManifestPath, $$"""
            @{
                ModuleVersion = '1.0.0'
                RootModule = 'Route.psm1'
                RequiredModules = @({{requirement}})
                FunctionsToExport = @('*')
            }
            """, token);
        return path;
    }

    private static Task<CommandSignatureHelp?> SignatureAsync(PowerShellSession session, WorkspaceCompletionRequest request) =>
        session.GetEditorCommandSignatureHelpAsync(new(request.WorkspaceRoot, request.Caller, request.CaretOffset, request.OpenScripts), Token);

    private static async Task AssertNoStaticAsync(PowerShellSession session, WorkspaceModuleCompletionTests.Files files)
    {
        foreach (var prefix in new[] { "Network\\Get-PsaParent^", Module + "\\Get-PsaRequired^" })
            Assert.DoesNotContain(await session.CompleteEditorAsync(files.Request(Import + prefix), Token),
                row => row.SourceDiskWitness is not null);
        Assert.Null(await session.GetWorkspaceModuleDefinitionAsync(files.Request(Import + $"{Module}\\Get-Psa^RequiredCheckpoint"), Token));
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

    private static string Escape(string path) => path.Replace("'", "''", StringComparison.Ordinal);
}
