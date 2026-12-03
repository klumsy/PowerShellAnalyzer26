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
    [InlineData("'./Parts/Ridge.psd1'")]
    [InlineData("'Parts\\Ridge.psd1'")]
    [InlineData("@{ ModuleName = './Parts/Ridge.psd1'; RequiredVersion = '2.1'; GUID = '946a12b7-6a57-4102-a5bf-bfddef5b1001' }")]
    public async Task UsesTheNestedManifestExportsThatNativePowerShellActuallyBinds(string nested)
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        var child = await WriteManifestFixtureAsync(files, nested);
        await using var session = new PowerShellSession("nested-manifest-proof");
        var request = files.Request(ManifestImport + "Network\\Get-PsaRidgeReading -Station Nor^");

        await using var native = new PowerShellSession("nested-manifest-native");
        var manifest = files.ManifestPath.Replace("'", "''", StringComparison.Ordinal);
        Assert.Equal([NestedFunction, "psaridge"], (await ExecuteAsync(native,
            $"(Import-Module -Name '{manifest}' -PassThru -ErrorAction Stop).ExportedCommands.Keys"))
            .Select(Assert.IsType<string>).Order(StringComparer.OrdinalIgnoreCase));
        Assert.Equal("ridge-source", Assert.Single(await ExecuteAsync(native, "Network\\psaridge -Station 'North Lab'")));

        var result = Assert.Single(await session.CompleteEditorAsync(request, Token), row => row.CompletionText == "'North Lab'");
        Assert.NotNull(result.SourceDiskWitness);
        Assert.Empty(session.NativeRunspace.SessionStateProxy.InvokeCommand.GetCommands(NestedFunction, CommandTypes.Function, false));
        var definition = Assert.IsType<WorkspaceModuleDefinitionLocation>(await session.GetWorkspaceModuleDefinitionAsync(
            files.Request(ManifestImport + "Network\\psar^idge"), Token));
        Assert.Equal(child, definition.Target.SourcePath);
        Assert.True(await definition.DiskWitness.IsCurrentAsync(Token));

        var signature = Assert.IsType<CommandSignatureHelp>(await session.GetEditorCommandSignatureHelpAsync(
            new(request.WorkspaceRoot, request.Caller, request.CaretOffset, request.OpenScripts), Token));
        Assert.Equal(NestedFile, signature.SourceFileName);
        Assert.Equal("Station", Assert.Single(signature.Signatures).ActiveParameter);
        await File.AppendAllTextAsync(Path.ChangeExtension(child, ".psd1"), "\n# manifest was edited", Token);
        Assert.False(await result.SourceDiskWitness.IsCurrentAsync(Token));
        Assert.False(await definition.DiskWitness.IsCurrentAsync(Token));
        Assert.False(await signature.SourceDiskWitness!.IsCurrentAsync(Token));
    }

    internal static async Task<string> WriteManifestFixtureAsync(WorkspaceModuleCompletionTests.Files files, string nested)
    {
        var child = await WriteFixtureAsync(files, "default", Token);
        await File.WriteAllTextAsync(Path.ChangeExtension(child, ".psd1"), """
            @{
                RootModule = 'Ridge.psm1'
                ModuleVersion = '2.1'
                GUID = '946a12b7-6a57-4102-a5bf-bfddef5b1001'
                FunctionsToExport = @('Get-PsaRidgeReading')
                AliasesToExport = @('psaridge')
            }
            """, Token);
        await File.WriteAllTextAsync(files.ManifestPath, $$"""
            @{
                RootModule = 'Route.psm1'
                ModuleVersion = '1.0'
                NestedModules = @({{nested}})
                FunctionsToExport = @('Get-PsaRidge*')
                AliasesToExport = @('psaridge')
            }
            """, Token);
        return child;
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task NestedManifestsOnlyExposeMembersAllowedThroughEveryExportFilter(bool rootScriptAllowsLeaf)
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        var child = await WriteManifestFixtureAsync(files, "'./Parts/Ridge.psd1'");
        var leaf = Directory.CreateDirectory(Path.Combine(files.Root, "Parts", "Sensors"));
        var sourcePath = Path.Combine(leaf.FullName, "Beacon.psm1");
        const string exported = "Get-PsaBeaconStatus";
        const string hidden = "Get-PsaBeaconPrivate";
        const string sourceText = """
            function Get-PsaBeaconStatus { param([ValidateSet('Cleared','Held')][string]$State) 'beacon-source' }
            function Get-PsaBeaconPrivate { 'not exported by the leaf manifest' }
            Export-ModuleMember -Function Get-PsaBeacon*
            """;
        await File.WriteAllTextAsync(sourcePath, sourceText, Token);
        if (rootScriptAllowsLeaf)
            await File.WriteAllTextAsync(child, "function Get-PsaRidgeReading { 'ridge-source' }\nExport-ModuleMember -Function Get-PsaBeacon*", Token);
        await File.WriteAllTextAsync(Path.ChangeExtension(sourcePath, ".psd1"), """
            @{ RootModule = 'Beacon.psm1'; ModuleVersion = '2.0'; FunctionsToExport = 'Get-PsaBeaconStatus' }
            """, Token);
        await File.WriteAllTextAsync(Path.ChangeExtension(child, ".psd1"), """
            @{ RootModule = 'Ridge.psm1'; ModuleVersion = '2.1'; NestedModules = './Sensors/Beacon.psd1'; FunctionsToExport = 'Get-PsaBeacon*'; AliasesToExport = @() }
            """, Token);
        await File.WriteAllTextAsync(files.ManifestPath, """
            @{ ModuleVersion = '1.0'; NestedModules = './Parts/Ridge.psd1'; FunctionsToExport = '*'; AliasesToExport = '*' }
            """, Token);

        await using var native = new PowerShellSession("nested-manifest-native-filter");
        var manifest = files.ManifestPath.Replace("'", "''", StringComparison.Ordinal);
        var nativeExports = await ExecuteAsync(native, $"(Import-Module -Name '{manifest}' -PassThru -ErrorAction Stop).ExportedCommands.Keys");
        await using var session = new PowerShellSession("nested-manifest-projected-filter");
        var rows = await session.CompleteEditorAsync(files.Request(ManifestImport + "Network\\^"), Token);
        var projected = rows.Where(row => row.ToolTip.StartsWith("Exported by Network", StringComparison.Ordinal)).ToArray();
        if (!rootScriptAllowsLeaf)
        {
            Assert.Empty(nativeExports);
            Assert.Empty(projected);
            return;
        }
        Assert.Equal(exported, Assert.Single(nativeExports));
        Assert.Equal("beacon-source", Assert.Single(await ExecuteAsync(native, $"Network\\{exported} -State Cleared")));
        Assert.Equal($"Network\\{exported}", Assert.Single(projected).CompletionText);
        Assert.Null(await session.GetWorkspaceModuleDefinitionAsync(files.Request(ManifestImport + $"Network\\{hidden}^"), Token));
        var request = files.Request(ManifestImport + $"Network\\{exported}^ -State 'Held'");
        var caller = new WorkspaceSource(files.CallerPath, "Caller.ps1", request.Caller.Text, null);
        var declaration = new WorkspaceSource(sourcePath, "Parts/Sensors/Beacon.psm1", sourceText, null);
        var references = Assert.IsType<WorkspaceReferences>(await session.FindWorkspaceReferencesAsync(
            new(files.Root, caller, request.CaretOffset - 2, new([caller, declaration], 0, false), []), Token));
        Assert.Equal([declaration, caller], references.Entries.Select(entry => entry.Source));
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("version")]
    [InlineData("guid")]
    [InlineData("cycle")]
    public async Task UnverifiedNestedManifestNeverProjectsOtherMembersOfTheGraph(string scenario)
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        var entry = scenario switch
        {
            "missing" => "'./Parts/Absent.psd1'",
            "version" => "@{ ModuleName = './Parts/Ridge.psd1'; RequiredVersion = '2.0' }",
            "guid" => "@{ ModuleName = './Parts/Ridge.psd1'; RequiredVersion = '2.1'; GUID = '946a12b7-6a57-4102-a5bf-bfddef5b1002' }",
            _ => "'./Loop.psd1'"
        };
        await WriteManifestFixtureAsync(files, entry);
        if (scenario == "cycle")
            await File.WriteAllTextAsync(Path.Combine(files.Root, "Loop.psd1"), "@{ ModuleVersion = '1.0'; NestedModules = './Network.psd1' }", Token);
        await using var session = new PowerShellSession("nested-manifest-rejected");
        Assert.DoesNotContain(await session.CompleteEditorAsync(files.Request(ManifestImport + "Network\\^"), Token),
            row => row.ToolTip.StartsWith("Exported by Network", StringComparison.Ordinal));
        Assert.Null(await session.GetWorkspaceModuleDefinitionAsync(files.Request(ManifestImport + "Network\\Get-PsaRidgeRea^ding"), Token));
    }

    [Fact]
    public async Task LoadingAnUnrelatedNamesakeRetiresPreviouslyReviewedNestedManifestCompletion()
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        await WriteManifestFixtureAsync(files, "'./Parts/Ridge.psd1'");
        await using var session = new PowerShellSession("nested-manifest-namesake");
        var request = files.Request(ManifestImport + "Network\\Get-PsaRidgeReading -Station Nor^");
        var result = Assert.Single(await session.CompleteEditorAsync(request, Token), row => row.CompletionText == "'North Lab'");
        var witness = result.SourceDiskWitness!;
        Assert.True(await witness.IsCurrentAsync(Token));
        var other = Directory.CreateDirectory(Path.Combine(files.Root, "Elsewhere"));
        var unrelated = Path.Combine(other.FullName, "Ridge.psd1");
        await File.WriteAllTextAsync(Path.Combine(other.FullName, "Ridge.psm1"), "function Get-PsaNamesake { 'unrelated' }", Token);
        await File.WriteAllTextAsync(unrelated, "@{ RootModule = 'Ridge.psm1'; ModuleVersion = '2.1' }", Token);
        await ExecuteAsync(session, $"Import-Module -Name '{unrelated.Replace("'", "''", StringComparison.Ordinal)}' -ErrorAction Stop");
        Assert.False(await witness.IsCurrentAsync(Token));
        Assert.DoesNotContain(await session.CompleteEditorAsync(request, Token), row => row.CompletionText == "'North Lab'");
    }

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
