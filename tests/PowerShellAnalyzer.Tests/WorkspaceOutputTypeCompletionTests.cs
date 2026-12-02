using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class WorkspaceOutputTypeCompletionTests
{
    internal const string Import = "Import-Module -Name \"$PSScriptRoot/Route.psm1\" -Force\n";
    internal const string Definition = """
        function Get-PsaRouteStatus {
            [OutputType([System.IO.FileInfo])]
            param()
            throw 'Source-only completion must not run this function'
        }
        """;

    [Theory]
    [InlineData(Import, "$route = Get-PsaRouteStatus; $route.Ex^Typos", "ExTypos", "Extension")]
    [InlineData(Import, "(Get-PsaRouteStatus).Op^", "Op", "OpenRead(")]
    [InlineData(Import, "$route = Get-PsaRouteStatus\n$route.^", "", "Extension")]
    [InlineData(Import, "Get-PsaRouteStatus | Select-Object -Property Name,Ex^Typo", "ExTypo", "Extension")]
    [InlineData(Import, "Get-PsaRouteStatus | Group-Object -Property ^", "", "Extension")]
    [InlineData(Import, "Get-PsaRouteStatus | Where-Object { $_.Ex^Typo -eq '.txt' }", "ExTypo", "Extension")]
    [InlineData("using module './Route.psm1'\n", "$route = Route\\Get-PsaRouteStatus; $route.Ex^", "Ex", "Extension")]
    [InlineData(". \"$PSScriptRoot/Route.ps1\"\n", "$route = Get-PsaRouteStatus; $route.Ex^Typo", "ExTypo", "Extension")]
    [InlineData(". \"$PSScriptRoot/Route.ps1\"\n", "Get-PsaRouteStatus | Select-Object -Property Ex^Typo", "ExTypo", "Extension")]
    public async Task CompletesVerifiedWorkspaceResultsWithoutImportingOrInvokingThem(string preamble, string query, string replaced, string expected)
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        var token = TestContext.Current.CancellationToken;
        await File.WriteAllTextAsync(files.ModulePath, Definition, token);
        await File.WriteAllTextAsync(Path.Combine(files.Root, "Route.ps1"), Definition, token);
        await using var session = new PowerShellSession("verified output");
        var request = files.Request(preamble + query);
        var rows = await session.CompleteEditorAsync(request, token);
        var result = Assert.Single(rows, item => item.CompletionText == expected);
        Assert.StartsWith("Declared output:", result.ToolTip);
        Assert.Equal(replaced, request.Caller.Text.Substring(result.ReplacementIndex, result.ReplacementLength));
        Assert.True(await result.SourceDiskWitness!.IsCurrentAsync(token));
        var events = await session.ExecuteAsync(new ExecutionRequest(
            "Get-Module -Name Route; Get-Command -Name Get-PsaRouteStatus -ListImported -ErrorAction Ignore"), token);
        await foreach (var evt in events.ReadAllAsync(token))
            if (evt is ExecutionCompletedEvent completed)
                Assert.Empty(completed.Summary.OutputObjects);
    }

    [Theory]
    [InlineData("Get-PsaRouteStatus | ForEach-Object -Process { $_ } | Select-Object -Property Ex^")]
    [InlineData("$route = Get-PsaRouteStatus; Set-Variable -Name route -Value 'new'; $route.Ex^")]
    [InlineData("if ($true) { $route = Get-PsaRouteStatus; $route.Ex^ }")]
    public async Task DoesNotCrossOpaqueStagesWritesOrConditionalScope(string query)
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        var token = TestContext.Current.CancellationToken;
        await File.WriteAllTextAsync(files.ModulePath, Definition, token);
        await using var session = new PowerShellSession("unknown result");
        Assert.DoesNotContain(await session.CompleteEditorAsync(files.Request(Import + query), token), Declared);
    }

    [Fact]
    public async Task RowsRetireWhenTheDependencyChangesOrALiveProducerTakesPrecedence()
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        var token = TestContext.Current.CancellationToken;
        await File.WriteAllTextAsync(files.ModulePath, Definition, token);
        await using var session = new PowerShellSession("lifetime");
        var request = files.Request(Import + "$route = Get-PsaRouteStatus; $route.Ext^");
        var row = Assert.Single(await session.CompleteEditorAsync(request, token), Declared);
        await File.WriteAllTextAsync(files.ModulePath, Definition.Replace("System.IO.FileInfo", "System.DateTime", StringComparison.Ordinal), token);
        Assert.False(await row.SourceDiskWitness!.IsCurrentAsync(token));
        Assert.DoesNotContain(await session.CompleteEditorAsync(request, token), Declared);
        await File.WriteAllTextAsync(files.ModulePath, Definition, token);
        row = Assert.Single(await session.CompleteEditorAsync(request, token), Declared);
        var events = await session.ExecuteAsync(new ExecutionRequest("function Get-PsaRouteStatus { [OutputType([datetime])] param() }"), token);
        await foreach (var evt in events.ReadAllAsync(token)) Assert.IsNotType<ErrorReceivedEvent>(evt);
        Assert.False(await row.SourceDiskWitness!.IsCurrentAsync(token));
        Assert.DoesNotContain(await session.CompleteEditorAsync(request, token), Declared);
    }

    [Fact]
    public async Task RejectsAModuleThatAlsoDeclaresThePipelineConsumer()
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        var token = TestContext.Current.CancellationToken;
        await File.WriteAllTextAsync(files.ModulePath, Definition + "\nfunction Select-Object { param($Property) }", token);
        await using var session = new PowerShellSession("consumer override");
        Assert.DoesNotContain(await session.CompleteEditorAsync(
            files.Request(Import + "Get-PsaRouteStatus | Select-Object -Property Ex^"), token), Declared);
    }

    [Fact]
    public async Task RechecksTheLiveConsumerAndDeclinesParameterSetSpecificTypes()
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        var token = TestContext.Current.CancellationToken;
        await File.WriteAllTextAsync(files.ModulePath, Definition, token);
        await using var session = new PowerShellSession("consumer lifetime");
        var request = files.Request(Import + "Get-PsaRouteStatus | Select-Object -Property Ext^");
        var row = Assert.Single(await session.CompleteEditorAsync(request, token), Declared);
        var events = await session.ExecuteAsync(new ExecutionRequest("function Select-Object { param($Property) }"), token);
        await foreach (var evt in events.ReadAllAsync(token)) Assert.IsNotType<ErrorReceivedEvent>(evt);
        Assert.False(await row.SourceDiskWitness!.IsCurrentAsync(token));

        var conditional = Definition.Replace("[System.IO.FileInfo]", "[System.IO.FileInfo], ParameterSetName='File'", StringComparison.Ordinal);
        await File.WriteAllTextAsync(files.ModulePath, conditional, token);
        Assert.DoesNotContain(await session.CompleteEditorAsync(
            files.Request(Import + "(Get-PsaRouteStatus).Ext^"), token), Declared);
    }

    private static bool Declared(CompletionItem row) => row.ToolTip.StartsWith("Declared output:", StringComparison.Ordinal);
}
