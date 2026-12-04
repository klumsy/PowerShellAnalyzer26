using System.Management.Automation.Language;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class WorkspaceDataPathVariableCompletionTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("json", "Get-Content -Raw -LiteralPath $psaInputPath | ConvertFrom-Json", ".Dep^Old", "Deployment", "Alder")]
    [InlineData("psd1", "Import-PowerShellDataFile -LiteralPath $psaInputPath", ".Dep^Old", "Deployment", "Alder")]
    [InlineData("csv", "Import-Csv -LiteralPath $psaInputPath", ".Dep^Old", "Deployment", "Alder")]
    [InlineData("xml", "[xml](Get-Content -Raw -LiteralPath $psaInputPath)", ".Dep^Old", "Deployment", "Alder")]
    [InlineData("strings", "ConvertFrom-StringData (Get-Content -Raw -LiteralPath $psaInputPath)", "['Dep^Old']", "'Deployment'", "Alder")]
    public async Task ReadsTheSavedResourceWithoutExecutingThePathAssignment(string kind, string load, string access,
        string insertion, string expected)
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        var filename = $"harbor [north].{kind}";
        var path = Path.Combine(files.Root, filename);
        var text = kind switch
        {
            "json" => """{"Deployment":"Alder"}""",
            "psd1" => "@{ Deployment = 'Alder' }",
            "csv" => "Deployment,Signal\nAlder,49",
            "xml" => "<Deployment>Alder</Deployment>",
            _ => "Deployment=Alder"
        };
        await File.WriteAllTextAsync(path, text, Token);
        await using var session = Session(files);
        var request = files.Request($"$psaInputPath = Join-Path $PSScriptRoot '{filename}'\n$psaSurvey = {load}\n$psaSurvey{access} # keep");
        var row = Assert.Single(await session.CompleteEditorAsync(request, Token), item => item.ToolTip.Contains(filename, StringComparison.Ordinal));
        Assert.Equal(insertion, row.CompletionText);
        Assert.Equal(kind == "strings" ? "'DepOld'" : "DepOld", request.Caller.Text.Substring(row.ReplacementIndex, row.ReplacementLength));
        Assert.True(await row.SourceDiskWitness!.IsCurrentAsync(Token));
        Assert.Null(session.NativeRunspace.SessionStateProxy.PSVariable.Get("psaInputPath"));
        Assert.Equal("# On disk", await File.ReadAllTextAsync(files.CallerPath, Token));

        var accepted = request.Caller.Text.Remove(row.ReplacementIndex, row.ReplacementLength).Insert(row.ReplacementIndex, insertion);
        await File.WriteAllTextAsync(files.CallerPath, accepted, Token);
        Assert.Equal(expected, Assert.Single(await ExecuteAsync(session, $"& '{CodeGeneration.EscapeSingleQuotedStringContent(files.CallerPath)}'")));
        await File.WriteAllTextAsync(path, text.Replace("Deployment", "Device", StringComparison.Ordinal), Token);
        Assert.False(await row.SourceDiskWitness.IsCurrentAsync(Token));
    }

    [Theory]
    [InlineData("'./config.json'")]
    [InlineData("\"$PSScriptRoot/config.json\"")]
    [InlineData("(Join-Path -Path $PSScriptRoot -ChildPath 'config.json')")]
    public async Task VerifiesLiteralAndParenthesizedInitializersAndLivePathBinding(string initializer)
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        await File.WriteAllTextAsync(Path.Combine(files.Root, "config.json"), WorkspaceConfigurationCompletionTests.Json, Token);
        await using var session = Session(files);
        var request = files.Request($"$psaInputPath = {initializer}\n$other = 42\n(Get-Content -Raw $psaInputPath | ConvertFrom-Json).Dep^Old");
        var row = Assert.Single(await session.CompleteEditorAsync(request, Token), WorkspaceConfigurationCompletionTests.IsConfiguration);
        Assert.Equal("Deployment", row.CompletionText);
        Assert.True(await row.SourceDiskWitness!.IsCurrentAsync(Token));
        await ExecuteAsync(session, "Set-Variable -Name psaInputPath -Value 'different.json' -Option ReadOnly");
        Assert.False(await row.SourceDiskWitness.IsCurrentAsync(Token));
        Assert.DoesNotContain(await session.CompleteEditorAsync(request, Token), WorkspaceConfigurationCompletionTests.IsConfiguration);
    }

    [Theory]
    [InlineData("if ($true) { $psaInputPath = './config.json' }")]
    [InlineData("$psaInputPath = './alternate.json'\n$psaInputPath = './config.json'")]
    [InlineData("$psaInputPath = './config.json'\n$script:psaInputPath = './alternate.json'")]
    [InlineData("[string]$psaInputPath = './config.json'")]
    [InlineData("$psaInputPath = Join-Path $PSScriptRoot 'config.json' -Resolve")]
    [InlineData("$psaInputPath = Join-Path $PSScriptRoot ('config' + '.json')")]
    [InlineData("$psaInputPath = Join-Path $PSScriptRoot '../config.json'")]
    [InlineData("$PSScriptRoot = '/tmp'\n$psaInputPath = Join-Path $PSScriptRoot 'config.json'")]
    [InlineData("function Join-Path { throw 'never run' }\n$psaInputPath = Join-Path $PSScriptRoot 'config.json'")]
    [InlineData("$psaInputPath = './config.json'\nSet-Location ..")]
    [InlineData("$psaInputPath = './*.json'")]
    public async Task RefusesAmbiguousDynamicAndUnprovedPaths(string initializer)
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        await File.WriteAllTextAsync(Path.Combine(files.Root, "config.json"), WorkspaceConfigurationCompletionTests.Json, Token);
        await using var session = Session(files);
        var request = files.Request(initializer + "\n(Get-Content -Raw $psaInputPath | ConvertFrom-Json).Dep^Old");
        Assert.DoesNotContain(await session.CompleteEditorAsync(request, Token), WorkspaceConfigurationCompletionTests.IsConfiguration);
    }

    private static PowerShellSession Session(WorkspaceModuleCompletionTests.Files files)
    {
        var session = new PowerShellSession("project data paths", objectInspection: null, preloadBundledManagement: true);
        session.NativeRunspace.SessionStateProxy.Path.SetLocation(files.Root);
        return session;
    }

    private static async Task<IReadOnlyList<object?>> ExecuteAsync(PowerShellSession session, string source)
    {
        var output = await session.ExecuteAsync(new ExecutionRequest(source), Token);
        await foreach (var evt in output.ReadAllAsync(Token))
        {
            Assert.False(evt is ErrorReceivedEvent, (evt as ErrorReceivedEvent)?.Text);
            if (evt is ExecutionCompletedEvent done) return done.Summary.OutputObjects;
        }
        throw new InvalidOperationException("PowerShell did not report completion.");
    }
}
