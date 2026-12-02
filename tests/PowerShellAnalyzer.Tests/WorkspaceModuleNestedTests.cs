using System.Management.Automation;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class WorkspaceModuleNestedTests
{
    internal const string NestedFile = "Parts/Ridge.psm1";
    internal const string NestedFunction = "Get-PsaRidgeReading";
    internal const string ManifestImport = "using module './Network.psd1'\n";
    internal const string NestedSource = """
        function Get-PsaRidgeReading {
            [CmdletBinding()]
            param([ValidateSet('North Lab', 'South Ridge')][string]$Station, [int]$Batch)
            'ridge-source'
        }
        function Get-PsaHiddenReading { throw 'Not exported' }
        Set-Alias psaridge Get-PsaRidgeReading
        Export-ModuleMember -Function Get-PsaRidgeReading -Alias psaridge
        """;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("nested-only", "Get-PsaRidgeReading,psaridge", "Parts/Ridge.psm1", "ridge-source")]
    [InlineData("empty-root", "Get-PsaRidgeReading,psaridge", "Parts/Ridge.psm1", "ridge-source")]
    [InlineData("default", "Get-PsaRidgeReading,Get-PsaSurveyInfo,psaridge", "Parts/Ridge.psm1", "ridge-source")]
    [InlineData("root-filter", "Get-PsaSurveyInfo", null, null)]
    [InlineData("manifest-filter", "Get-PsaRidgeReading", "Parts/Ridge.psm1", "ridge-source")]
    [InlineData("root-overrides", "Get-PsaRidgeReading,psaridge", "Route.psm1", "root-source")]
    [InlineData("ordered", "Get-PsaRidgeReading,Get-PsaSurveyInfo,psaridge", "Parts/Latest.psm1", "latest-source")]
    [InlineData("root-alias", "Get-PsaRidgeReading,psasurvey", "Parts/Ridge.psm1", "ridge-source")]
    [InlineData("alias-shadows", "Get-PsaRidgeReading,Get-PsaSurveyInfo,psaridge", "Parts/Ridge.psm1", "ridge-source")]
    public async Task ManifestProjectionAgreesWithAnExplicitNativeImport(string scenario, string exports,
        string? definition, string? value)
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        await WriteFixtureAsync(files, scenario, Token);
        var expected = exports.Split(',').Order(StringComparer.OrdinalIgnoreCase).ToArray();
        await using var session = new PowerShellSession("nested-module-proof");
        var baseline = await session.CompleteEditorAsync(files.Request(ManifestImport + "Network\\^"), Token);
        Assert.Equal(expected.Select(name => $"Network\\{name}"), baseline
            .Where(row => row.ToolTip.StartsWith("Exported by Network", StringComparison.Ordinal))
            .Select(row => row.CompletionText).Order(StringComparer.OrdinalIgnoreCase));
        Assert.Empty(session.NativeRunspace.SessionStateProxy.InvokeCommand.GetCommands(
            NestedFunction, CommandTypes.Function, nameIsPattern: false));

        var bound = await session.GetWorkspaceModuleDefinitionAsync(
            files.Request(ManifestImport + "Network\\Get-PsaRidgeRea^ding"), Token);
        if (definition is null) Assert.Null(bound);
        else
        {
            Assert.Equal(Path.Combine(files.Root, definition.Replace('/', Path.DirectorySeparatorChar)), bound?.Target.SourcePath);
            Assert.Equal("Network", bound?.ModuleName);
        }

        var manifest = files.ManifestPath.Replace("'", "''", StringComparison.Ordinal);
        var actual = await ExecuteAsync(session, $"(Import-Module -Name '{manifest}' -PassThru -ErrorAction Stop).ExportedCommands.Keys");
        Assert.Equal(expected, actual.Select(row => Assert.IsType<string>(row)).Order(StringComparer.OrdinalIgnoreCase));
        if (value is not null)
        {
            Assert.Equal(value, Assert.Single(await ExecuteAsync(session, $"Network\\{NestedFunction}")));
            if (expected.Contains("psaridge"))
                Assert.Equal(scenario == "alias-shadows" ? "survey" : value,
                    Assert.Single(await ExecuteAsync(session, "Network\\psaridge")));
        }
    }

    [Fact]
    public async Task DraftParametersAndExactSourceKeepAWholeGraphWitness()
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        var childPath = await WriteFixtureAsync(files, "default", Token);
        var overrideText = "# Draft module\n" +
            NestedSource.Replace("$Station", "$Lane", StringComparison.Ordinal);
        var draft = new WorkspaceScriptSnapshot(childPath, overrideText, 8);
        await using var session = new PowerShellSession("nested-module-draft");
        var prefix = "Import-Module \"$PSScriptRoot/Network.psd1\"\n";
        var completion = await session.CompleteEditorAsync(files.Request(prefix + $"Network\\{NestedFunction} -Lane No^", draft), Token);
        Assert.Contains(completion, row => row.CompletionText == "'North Lab'");

        var request = files.Request(prefix + $"Network\\{NestedFunction} -Lane 'North ^Lab'", draft);
        var signature = Assert.IsType<CommandSignatureHelp>(await session.GetEditorCommandSignatureHelpAsync(
            new WorkspaceSignatureHelpRequest(request.WorkspaceRoot, request.Caller, request.CaretOffset, request.OpenScripts), Token));
        Assert.Equal(CommandSignatureSource.LocalModuleDraft, signature.Source);
        Assert.Equal(NestedFile, signature.SourceFileName);
        Assert.Equal("Lane", Assert.Single(signature.Signatures).ActiveParameter);

        var definition = Assert.IsType<WorkspaceModuleDefinitionLocation>(await session.GetWorkspaceModuleDefinitionAsync(
            files.Request(prefix + "Network\\Get-PsaRidgeRea^ding", draft), Token));
        Assert.Same(draft, definition.Target);
        Assert.Equal(overrideText.IndexOf(NestedFunction, StringComparison.Ordinal), definition.NameOffset);
        var script = new WorkspaceSource(files.CallerPath, "Caller.ps1", request.Caller.Text, null);
        var source = new WorkspaceSource(childPath, NestedFile, overrideText, null);
        var references = Assert.IsType<WorkspaceReferences>(await session.FindWorkspaceReferencesAsync(
            new(files.Root, script, script.Text.IndexOf(NestedFunction, StringComparison.Ordinal), new([script, source], 0, false), [draft]), Token));
        Assert.Equal(new[] { source, script }, references.Entries.Select(row => row.Source));
        Assert.True(await definition.DiskWitness.IsCurrentAsync(Token));
        Assert.True(await signature.SourceDiskWitness!.IsCurrentAsync(Token));
        await File.AppendAllTextAsync(files.ModulePath, "\n# root changed since review", Token);
        Assert.False(await definition.DiskWitness.IsCurrentAsync(Token));
        Assert.False(await signature.SourceDiskWitness!.IsCurrentAsync(Token));
        Assert.False(await references.AnchorWitness!.IsCurrentAsync(Token));
    }

    [Theory]
    [InlineData("@(@{ ModuleName = 'External'; ModuleVersion = '1.0' })")]
    [InlineData("@('../Ridge.psm1')")]
    [InlineData("@('Parts/Ridge.psm1', 'Parts/Ridge.psm1')")]
    [InlineData("@('Parts/Ridge.psm1', 'External.dll')")]
    [InlineData("@('Parts/Ridge.psm1', 'Missing.psm1')")]
    public async Task DeclinesUnverifiedNestedDependencies(string nested)
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        await WriteFixtureAsync(files, "default", Token);
        await File.WriteAllTextAsync(files.ManifestPath,
            $"@{{ RootModule = 'Route.psm1'; ModuleVersion = '1.0'; NestedModules = {nested} }}", Token);
        await using var session = new PowerShellSession("nested-module-rejected");
        var rows = await session.CompleteEditorAsync(files.Request(ManifestImport + "Network\\^"), Token);
        Assert.DoesNotContain(rows, row => row.ToolTip.StartsWith("Exported by Network", StringComparison.Ordinal));
        Assert.Null(await session.GetWorkspaceModuleDefinitionAsync(
            files.Request(ManifestImport + "Network\\Get-PsaRidgeRea^ding"), Token));
    }

    [Fact]
    public async Task PassiveToolingDoesNotRunAnExecutableNestedModule()
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        var childPath = await WriteFixtureAsync(files, "default", Token);
        var marker = Path.Combine(files.Root, "unexpected-execution.txt");
        await File.WriteAllTextAsync(childPath, $"[IO.File]::WriteAllText('{marker.Replace("'", "''", StringComparison.Ordinal)}', 'unexpected')\n" +
            NestedSource, Token);
        await using var session = new PowerShellSession("nested-module-no-execution");
        var rows = await session.CompleteEditorAsync(files.Request(ManifestImport + "Network\\^"), Token);
        Assert.DoesNotContain(rows, row => row.ToolTip.StartsWith("Exported by Network", StringComparison.Ordinal));
        Assert.False(File.Exists(marker));
    }

    [Fact]
    public async Task DoesNotSuggestAnAliasWhoseTargetIsNotAvailableToTheCaller()
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        var childPath = await WriteFixtureAsync(files, "default", Token);
        await File.WriteAllTextAsync(childPath, NestedSource.Replace(
            "Export-ModuleMember -Function Get-PsaRidgeReading -Alias psaridge",
            "Export-ModuleMember -Alias psaridge", StringComparison.Ordinal), Token);
        await using var session = new PowerShellSession("nested-module-private-alias-target");
        var rows = await session.CompleteEditorAsync(files.Request(ManifestImport + "Network\\^"), Token);
        Assert.Contains(rows, row => row.CompletionText == "Network\\Get-PsaSurveyInfo");
        Assert.DoesNotContain(rows, row => row.CompletionText is "Network\\psaridge" or "Network\\Get-PsaRidgeReading");
        Assert.Null(await session.GetWorkspaceModuleDefinitionAsync(
            files.Request(ManifestImport + "Network\\psa^ridge"), Token));
    }

    internal static async Task<string> WriteFixtureAsync(WorkspaceModuleCompletionTests.Files files, string scenario, CancellationToken token)
    {
        var folder = Directory.CreateDirectory(Path.Combine(files.Root, "Parts"));
        var child = Path.Combine(folder.FullName, "Ridge.psm1");
        await File.WriteAllTextAsync(child, NestedSource, token);
        if (scenario == "ordered")
            await File.WriteAllTextAsync(Path.Combine(folder.FullName, "Latest.psm1"),
                "function Get-PsaRidgeReading { param($Signal) 'latest-source' }", token);
        const string root = "function Get-PsaSurveyInfo { param($Mode) 'survey' }";
        var script = scenario switch
        {
            "root-filter" => root + "\nExport-ModuleMember -Function Get-PsaSurveyInfo",
            "root-overrides" => "function Get-PsaRidgeReading { param($Region) 'root-source' }",
            "root-alias" => "Set-Alias psasurvey Get-PsaRidgeReading\nExport-ModuleMember -Function Get-PsaRidgeReading -Alias psasurvey",
            "alias-shadows" => root + "\nSet-Alias psaridge Get-PsaSurveyInfo",
            _ => root
        };
        await File.WriteAllTextAsync(files.ModulePath, script, token);
        var rootField = scenario switch
        {
            "nested-only" => "",
            "empty-root" => "RootModule = ''; ",
            _ => "RootModule = 'Route.psm1'; "
        };
        var second = scenario == "ordered" ? ", './Parts/Latest.psm1'" : "";
        var filter = scenario == "manifest-filter"
            ? "FunctionsToExport = @('Get-PsaRidgeReading'); AliasesToExport = @(); " : "";
        await File.WriteAllTextAsync(files.ManifestPath,
            $"@{{ {rootField}ModuleVersion = '1.0'; NestedModules = @('./Parts/Ridge.psm1'{second}); {filter}}}", token);
        return child;
    }

    private static async Task<IReadOnlyList<object?>> ExecuteAsync(PowerShellSession session, string script)
    {
        var reader = await session.ExecuteAsync(new(script), Token);
        ExecutionSummary? summary = null;
        await foreach (var item in reader.ReadAllAsync(Token))
        {
            Assert.IsNotType<ErrorReceivedEvent>(item);
            if (item is ExecutionCompletedEvent completed) summary = completed.Summary;
        }
        return Assert.IsType<ExecutionSummary>(summary).OutputObjects;
    }
}
