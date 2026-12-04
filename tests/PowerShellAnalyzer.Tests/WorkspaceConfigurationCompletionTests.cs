using System.Management.Automation;
using System.Management.Automation.Language;
using System.Text;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class WorkspaceConfigurationCompletionTests
{
    internal const string Data = "@{ Deployment = @{ 'Relay Station' = 'Alder'; Targets = @(@{ Endpoint = 'coast' }, @{ Endpoint = 'harbor' }) } }";
    internal const string Json = """{"Deployment":{"Relay Station":"Alder","Targets":[{"Endpoint":"coast"},{"Endpoint":"harbor"}]}}""";
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(false, "(Import-PowerShellDataFile ./config.psd1).Deployment['Rel^Old']", "'RelOld'", "'Relay Station'", "Alder")]
    [InlineData(false, "(Microsoft.PowerShell.Utility\\Import-PowerShellDataFile -LiteralPath \"$PSScriptRoot/config [local].psd1\").Deployment.Targets[1].End^Old", "EndOld", "Endpoint", "harbor")]
    [InlineData(false, "$configuration = Import-PowerShellDataFile -Path './config.psd1'\n$configuration.Deployment.Rel^Old", "RelOld", "'Relay Station'", "Alder")]
    [InlineData(false, "#region @1 Deployment settings\n$config = Import-PowerShellDataFile -LiteralPath \"$PSScriptRoot/config [local].psd1\"\n$config.Deployment['Rel^Old']\n#endregion", "'RelOld'", "'Relay Station'", "Alder")]
    [InlineData(false, "$config = Import-PowerShellDataFile -LiteralPath (Join-Path $PSScriptRoot 'config [local].psd1')\n$config.Deployment['Rel^Old']", "'RelOld'", "'Relay Station'", "Alder")]
    [InlineData(true, "(Get-Content -Raw ./config.json | ConvertFrom-Json).Deployment.Targets[1].End^Old", "EndOld", "Endpoint", "harbor")]
    [InlineData(true, "(ConvertFrom-Json -InputObject (Get-Content -Raw './config.json')).Deployment.Targets[1].End^Old", "EndOld", "Endpoint", "harbor")]
    [InlineData(true, "(ConvertFrom-Json (Get-Content -Raw -LiteralPath './config.json') -AsHashtable).Deployment['Rel^Old']", "'RelOld'", "'Relay Station'", "Alder")]
    [InlineData(true, "(Microsoft.PowerShell.Management\\Get-Content -LiteralPath \"$PSScriptRoot/config [local].json\" -Raw | Microsoft.PowerShell.Utility\\ConvertFrom-Json -AsHashtable).Deployment['Rel^Old']", "'RelOld'", "'Relay Station'", "Alder")]
    [InlineData(true, "(ConvertFrom-Json (Get-Content -Raw -LiteralPath (Microsoft.PowerShell.Management\\Join-Path -ChildPath 'config [local].json' -Path ${PSScriptRoot}))).Deployment.Targets[1].End^Old", "EndOld", "Endpoint", "harbor")]
    [InlineData(true, "$configuration = Get-Content -Path './config.json' -Raw | ConvertFrom-Json\n$configuration.Deployment.Rel^Old", "RelOld", "'Relay Station'", "Alder")]
    [InlineData(true, "#region @1 Deployment settings\n$config = Get-Content -Raw -LiteralPath \"$PSScriptRoot/config [local].json\" | ConvertFrom-Json -AsHashtable\n$config.Deployment['Rel^Old']\n#endregion", "'RelOld'", "'Relay Station'", "Alder")]
    public async Task CompletionMatchesNativeReadsAndReplacesOnlyTheMember(bool json, string marked, string replaced, string inserted, string result)
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        var extension = json ? ".json" : ".psd1";
        var filename = (marked.Contains(" [local]", StringComparison.Ordinal) ? "config [local]" : "config") + extension;
        await File.WriteAllTextAsync(Path.Combine(files.Root, filename), json ? Json : Data,
            json && filename.Contains('[') ? Encoding.Unicode : new UTF8Encoding(false), Token);
        await using var session = Session(files);
        var request = files.Request(marked + " # keep the comment");
        var suggestion = Assert.Single(await session.CompleteEditorAsync(request, Token), IsConfiguration);
        Assert.Equal(inserted, suggestion.CompletionText);
        Assert.Equal(replaced, request.Caller.Text.Substring(suggestion.ReplacementIndex, suggestion.ReplacementLength));
        Assert.True(await suggestion.SourceDiskWitness!.IsCurrentAsync(Token));
        Assert.Equal("# On disk", await File.ReadAllTextAsync(files.CallerPath, Token));

        var accepted = request.Caller.Text.Remove(suggestion.ReplacementIndex, suggestion.ReplacementLength)
            .Insert(suggestion.ReplacementIndex, inserted);
        await File.WriteAllTextAsync(files.CallerPath, accepted, Token);
        var results = await ExecuteAsync(session, $"& '{CodeGeneration.EscapeSingleQuotedStringContent(files.CallerPath)}'");
        Assert.Equal(result, Assert.Single(results));
    }

    [Theory]
    [InlineData("66zg-Workspace-PowerShell-Data-IntelliSense-Demo.ps1", "'Relay Station'", "'Rel", "Alder North")]
    [InlineData("66zh-Workspace-Json-IntelliSense-Demo.ps1", "Endpoint", "End", "harbor.example.net")]
    public async Task ShippedDemoCompletesBeforeRunning(string scriptName, string expected, string prefix, string nativeValue)
    {
        var workspace = Path.Combine(TestPaths.FindRepoRoot(), "scripts");
        var path = Path.Combine(workspace, scriptName);
        var text = await File.ReadAllTextAsync(path, Token);
        var caret = text.LastIndexOf(expected, StringComparison.Ordinal) + prefix.Length;
        Assert.True(caret >= prefix.Length);
        await using var session = new PowerShellSession("config-file-demo", objectInspection: null, preloadBundledManagement: true);
        var row = Assert.Single(await session.CompleteEditorAsync(new WorkspaceCompletionRequest(workspace,
            new(path, text, 1), caret, []), Token), IsConfiguration);
        Assert.Equal(expected, row.CompletionText);
        Assert.True(await row.SourceDiskWitness!.IsCurrentAsync(Token));
        Assert.Equal(nativeValue, Assert.Single(await ExecuteAsync(session, $"& '{CodeGeneration.EscapeSingleQuotedStringContent(path)}'")));
    }

    [Theory]
    [InlineData("Get-Content")]
    [InlineData("ConvertFrom-Json")]
    [InlineData("Import-PowerShellDataFile")]
    public async Task ReplacingEitherStockCommandRetiresASuggestion(string overridden)
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        await SeedAsync(files);
        await using var session = Session(files);
        var request = files.Request((overridden == "Import-PowerShellDataFile"
            ? "(Import-PowerShellDataFile ./config.psd1)" : "(Get-Content -Raw ./config.json | ConvertFrom-Json)") + ".Dep^Old");
        var choice = Assert.Single(await session.CompleteEditorAsync(request, Token), IsConfiguration);
        Assert.True(await choice.SourceDiskWitness!.IsCurrentAsync(Token));
        await ExecuteAsync(session, $"function {overridden} {{ throw 'completion must not call me' }}");
        Assert.False(await choice.SourceDiskWitness.IsCurrentAsync(Token));
        Assert.DoesNotContain(await session.CompleteEditorAsync(request, Token), IsConfiguration);
    }

    [Theory]
    [InlineData("function Join-Path { $global:psaDataJoinRan = $true; throw 'never run' }")]
    [InlineData("Set-Alias Join-Path Write-Output")]
    [InlineData("$PSDefaultParameterValues['Join-Path:Resolve'] = $true")]
    public async Task JoinedDataRechecksTheLivePathBuilderBeforeInsertion(string change)
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        await SeedAsync(files);
        await using var session = Session(files);
        var request = files.Request("(Get-Content -Raw -LiteralPath (Join-Path $PSScriptRoot 'config.json') | ConvertFrom-Json).Dep^Old");
        var row = Assert.Single(await session.CompleteEditorAsync(request, Token), IsConfiguration);
        Assert.True(await row.SourceDiskWitness!.IsCurrentAsync(Token));

        await ExecuteAsync(session, change);
        Assert.False(await row.SourceDiskWitness.IsCurrentAsync(Token));
        Assert.DoesNotContain(await session.CompleteEditorAsync(request, Token), IsConfiguration);
        Assert.Equal(false, Assert.Single(await ExecuteAsync(session, "[bool]$global:psaDataJoinRan")));
    }

    [Fact]
    public async Task JoinedDataUsesTheSavedCallerNotTheWorkingDirectory()
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        using var elsewhere = new WorkspaceModuleCompletionTests.Files();
        var folder = Directory.CreateDirectory(Path.Combine(files.Root, "Deployment [test]")).FullName;
        await File.WriteAllTextAsync(Path.Combine(folder, "config.psd1"), Data, Token);
        await using var session = Session(files);
        var request = files.Request("(Import-PowerShellDataFile -LiteralPath (Join-Path -Path $PSScriptRoot -ChildPath 'Deployment [test]/config.psd1')).Dep^Old");
        var row = Assert.Single(await session.CompleteEditorAsync(request, Token), IsConfiguration);
        await ExecuteAsync(session, $"Set-Location -LiteralPath '{CodeGeneration.EscapeSingleQuotedStringContent(elsewhere.Root)}'");
        Assert.True(await row.SourceDiskWitness!.IsCurrentAsync(Token));
        Assert.Equal("Deployment", Assert.Single(await session.CompleteEditorAsync(request, Token), IsConfiguration).CompletionText);

        await ExecuteAsync(session, "Set-Location Env:");
        Assert.False(await row.SourceDiskWitness.IsCurrentAsync(Token));
        Assert.DoesNotContain(await session.CompleteEditorAsync(request, Token), IsConfiguration);
    }

    [Theory]
    [InlineData("(Get-Content ./config.json | ConvertFrom-Json).Dep^Old")]
    [InlineData("(Get-Content -Raw ./config.json | ConvertFrom-Json -InputObject '{}').Dep^Old")]
    [InlineData("(ConvertFrom-Json -InputObject (Get-Content -Raw ./config.json | Select-Object -First 1)).Dep^Old")]
    [InlineData("(Get-Content -Raw -Path './*.json' | ConvertFrom-Json).Dep^Old")]
    [InlineData("(Get-Content -Raw ./config.json 2>$null | ConvertFrom-Json).Dep^Old")]
    [InlineData("(Get-Content -Raw \"$home/config.json\" | ConvertFrom-Json).Dep^Old")]
    [InlineData("(Get-Content -Raw ./config.json | ConvertFrom-Json -NoEnumerate).Dep^Old")]
    [InlineData("(Get-Content -Raw ./config.json | ConvertFrom-Json)['Dep^Old']")]
    [InlineData("(Get-Content -Raw ./config.json | ConvertFrom-Json -AsHashtable)[0].Dep^Old")]
    [InlineData("(Import-PowerShellDataFile ./config.psd1)[0].Dep^Old")]
    [InlineData("(Import-PowerShellDataFile './config.psd1','./other.psd1').Dep^Old")]
    [InlineData("function Get-Content { throw 'never execute' }; (Get-Content -Raw ./config.json | ConvertFrom-Json).Dep^Old")]
    [InlineData("function Join-Path { throw 'never execute' }; (Import-PowerShellDataFile (Join-Path $PSScriptRoot 'config.psd1')).Dep^Old")]
    [InlineData("(Import-PowerShellDataFile (Join-Path $PSScriptRoot 'config.psd1' -Resolve)).Dep^Old")]
    [InlineData("(Import-PowerShellDataFile (Join-Path $PSScriptRoot ('config' + '.psd1'))).Dep^Old")]
    [InlineData("(Import-PowerShellDataFile (Join-Path $PSScriptRoot '../config.psd1')).Dep^Old")]
    [InlineData("(Get-Content -Raw -Path (Join-Path $PSScriptRoot 'config [local].json') | ConvertFrom-Json).Dep^Old")]
    [InlineData("(Get-Content -Raw -LiteralPath (Join-Path $PSScriptRoot '*.json') | ConvertFrom-Json).Dep^Old")]
    public async Task UnsupportedPipelineOrAccessAddsNoSourceCandidate(string marked)
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        await SeedAsync(files);
        await using var session = Session(files);
        Assert.DoesNotContain(await session.CompleteEditorAsync(files.Request(marked), Token), IsConfiguration);
    }

    [Theory]
    [InlineData("@{ Deployment = @{ Endpoint = (Get-Date) } }")]
    [InlineData("@{ Deployment = @{ Endpoint = \"$env:HOME\" } }")]
    [InlineData("@{ Deployment = [ordered]@{ Endpoint = 'out' } }")]
    [InlineData("@{ Deployment = @{ Endpoint = 1; endpoint = 2 } }")]
    [InlineData("@{ Deployment = @{ Endpoint = 1 }; Replace = $configuration }")]
    [InlineData("using module './ShouldNotBeImported.psm1'\n@{ Deployment = @{ Endpoint = 1 } }")]
    public void RefusesNonLiteralOrAmbiguousDataFiles(string source) => Assert.Null(SourceRecordOutput.ReadPowerShellDataFile(source, Token));

    [Fact]
    public async Task ReplacementLocationAndLinkedFilesDoNotRetainDiskAuthority()
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        using var outside = new WorkspaceModuleCompletionTests.Files();
        await SeedAsync(files);
        await SeedAsync(outside);
        var request = files.Request("(Get-Content -Raw ./config.json | ConvertFrom-Json).Deployment.Rel^Old");
        await using var session = Session(files);
        var location = session.NativeRunspace.SessionStateProxy.Path;
        var choice = Assert.Single(await session.CompleteEditorAsync(request, Token), IsConfiguration);
        location.SetLocation(outside.Root);
        Assert.False(await choice.SourceDiskWitness!.IsCurrentAsync(Token));
        Assert.DoesNotContain(await session.CompleteEditorAsync(request, Token), IsConfiguration);

        location.SetLocation(files.Root);
        var config = Path.Combine(files.Root, "config.json");
        var replacement = Path.Combine(files.Root, "replacement.json");
        await File.WriteAllTextAsync(replacement, Json.Replace("Relay Station", "Relay Cluster", StringComparison.Ordinal), Token);
        File.SetLastWriteTimeUtc(replacement, File.GetLastWriteTimeUtc(config));
        File.Move(replacement, config, overwrite: true);
        Assert.False(await choice.SourceDiskWitness.IsCurrentAsync(Token));
        Assert.Equal("'Relay Cluster'", Assert.Single(await session.CompleteEditorAsync(request, Token), IsConfiguration).CompletionText);

        if (!OperatingSystem.IsWindows())
        {
            File.Delete(config);
            File.CreateSymbolicLink(config, Path.Combine(outside.Root, "config.json"));
            Assert.DoesNotContain(await session.CompleteEditorAsync(request, Token), IsConfiguration);
        }
    }

    internal static bool IsConfiguration(CompletionItem item) =>
        item.ToolTip.StartsWith("Source record output: PowerShell data ", StringComparison.Ordinal) ||
        item.ToolTip.StartsWith("Source record output: JSON ", StringComparison.Ordinal);

    private static async Task SeedAsync(WorkspaceModuleCompletionTests.Files files)
    {
        await File.WriteAllTextAsync(Path.Combine(files.Root, "config.psd1"), Data, Token);
        await File.WriteAllTextAsync(Path.Combine(files.Root, "config.json"), Json, Token);
        await File.WriteAllTextAsync(Path.Combine(files.Root, "config [local].json"), Json, Token);
    }

    private static PowerShellSession Session(WorkspaceModuleCompletionTests.Files files)
    {
        var session = new PowerShellSession("config-files", objectInspection: null, preloadBundledManagement: true);
        session.NativeRunspace.SessionStateProxy.Path.SetLocation(files.Root);
        return session;
    }

    private static async Task<IReadOnlyList<object?>> ExecuteAsync(PowerShellSession session, string text)
    {
        var events = await session.ExecuteAsync(new ExecutionRequest(text), Token);
        await foreach (var entry in events.ReadAllAsync(Token))
        {
            Assert.False(entry is ErrorReceivedEvent, (entry as ErrorReceivedEvent)?.Text);
            if (entry is ExecutionCompletedEvent completed) return completed.Summary.OutputObjects;
        }
        throw new InvalidOperationException("PowerShell did not report completion.");
    }
}
