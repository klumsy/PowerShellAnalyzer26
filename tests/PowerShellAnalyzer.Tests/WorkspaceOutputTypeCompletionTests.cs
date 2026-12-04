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
    [InlineData("$route = Get-PsaRouteStatus; $route.Ex^Typos", "ExTypos", "Extension")]
    [InlineData("(Get-PsaRouteStatus).Op^", "Op", "OpenRead(")]
    [InlineData("$route = Get-PsaRouteStatus\n$route.^", "", "Extension")]
    [InlineData("Get-PsaRouteStatus | Select-Object -Property Name,Ex^Typo", "ExTypo", "Extension")]
    [InlineData("Get-PsaRouteStatus | Group-Object -Property ^", "", "Extension")]
    [InlineData("Get-PsaRouteStatus | Where-Object { $_.Ex^Typo -eq '.txt' }", "ExTypo", "Extension")]
    [InlineData("function Invoke-Outer {\n    function Get-PsaRouteStatus { [OutputType([System.IO.FileInfo])] param() }\n    (Get-PsaRouteStatus).Ex^\n}", "Ex", "Extension")]
    public async Task CompletesAnUnsavedFunctionOutputWithoutExecutingTheFunctionOrItsSetup(string marked, string replaced, string expected)
    {
        const string setup = "$routeFilter = '*.txt'\n";
        var source = (marked.StartsWith("function ", StringComparison.Ordinal) ? "" : Definition + "\n" + setup) + marked;
        var caret = source.IndexOf('^');
        source = source.Remove(caret, 1);
        var token = TestContext.Current.CancellationToken;
        await using var session = new PowerShellSession("draft declared output");
        var native = await session.CompleteAsync(source, caret, token);
        var rows = await session.CompleteEditorAsync(source, caret, token);
        if (native.Count > 0) Assert.Equal(native, rows);
        else
        {
            var row = Assert.Single(rows, candidate => candidate.CompletionText == expected);
            Assert.StartsWith("Declared output: Get-PsaRouteStatus in this draft", row.ToolTip);
            Assert.Equal(replaced, source.Substring(row.ReplacementIndex, row.ReplacementLength));
            Assert.True(await row.SourceDiskWitness!.IsCurrentAsync(token));
        }
        var events = await session.ExecuteAsync(new ExecutionRequest(
            "Get-Command Get-PsaRouteStatus,Invoke-Outer -ListImported -ErrorAction Ignore; Get-Variable routeFilter -ErrorAction Ignore"), token);
        await foreach (var evt in events.ReadAllAsync(token))
        {
            Assert.IsNotType<ErrorReceivedEvent>(evt);
            if (evt is ExecutionCompletedEvent completed) Assert.Empty(completed.Summary.OutputObjects);
        }
    }

    [Theory]
    [InlineData("Invoke-PossibleRebind\n(Get-PsaRouteStatus).Ex^")]
    [InlineData("Set-Alias Get-PsaRouteStatus Get-Date\n(Get-PsaRouteStatus).Ex^")]
    [InlineData("if ($true) { (Get-PsaRouteStatus).Ex^ }")]
    [InlineData("function Get-PsaRouteStatus { param() }\n(Get-PsaRouteStatus).Ex^")]
    [InlineData("function Select-Object {}\nGet-PsaRouteStatus | Select-Object -Property Ex^")]
    [InlineData("Get-PsaRouteStatus | ForEach-Object { $_ } | Select-Object -Property Ex^")]
    [InlineData("[string]$route = ''\n$route = Get-PsaRouteStatus\n$route.Ex^")]
    public async Task DeclinesAnUnprovedLocalProducerOrConsumer(string marked)
    {
        var token = TestContext.Current.CancellationToken;
        var source = Definition + "\n" + marked;
        var caret = source.IndexOf('^');
        await using var session = new PowerShellSession("unproved draft output");
        Assert.DoesNotContain(await session.CompleteEditorAsync(source.Remove(caret, 1), caret, token), Declared);
    }

    [Theory]
    [InlineData("function Get-PsaRouteStatus {}", "$route = Get-PsaRouteStatus; $route.Ext^Typo")]
    [InlineData("$route = 'other binding'", "$route = Get-PsaRouteStatus; $route.Ext^Typo")]
    [InlineData("function Select-Object {}", "Get-PsaRouteStatus | Select-Object -Property Ext^Typo")]
    public async Task DraftRowsExpireWhenAnExactLiveBindingChanges(string command, string marked)
    {
        var token = TestContext.Current.CancellationToken;
        var source = Definition + "\n" + marked;
        var caret = source.IndexOf('^');
        source = source.Remove(caret, 1);
        await using var session = new PowerShellSession("draft output binding change");
        var row = Assert.Single(await session.CompleteEditorAsync(source, caret, token), Declared);
        Assert.True(await row.SourceDiskWitness!.IsCurrentAsync(token));
        var events = await session.ExecuteAsync(new ExecutionRequest(command), token);
        await foreach (var evt in events.ReadAllAsync(token)) Assert.IsNotType<ErrorReceivedEvent>(evt);
        Assert.False(await row.SourceDiskWitness.IsCurrentAsync(token));
        Assert.DoesNotContain(await session.CompleteEditorAsync(source, caret, token), Declared);
    }

    [Theory]
    [InlineData(Import, "$route = Get-PsaRouteStatus; $route.Ex^Typos", "ExTypos", "Extension")]
    [InlineData(Import, "(Get-PsaRouteStatus).Op^", "Op", "OpenRead(")]
    [InlineData(Import, "$route = Get-PsaRouteStatus\n$route.^", "", "Extension")]
    [InlineData(Import, "Get-PsaRouteStatus | Select-Object -Property Name,Ex^Typo", "ExTypo", "Extension")]
    [InlineData(Import, "Get-PsaRouteStatus | Group-Object -Property ^", "", "Extension")]
    [InlineData(Import, "Get-PsaRouteStatus | Where-Object { $_.Ex^Typo -eq '.txt' }", "ExTypo", "Extension")]
    [InlineData(Import, "Get-PsaRouteStatus | ForEach-Object -Parallel { $part = $PSItem.Ex^Typo; $part }", "ExTypo", "Extension")]
    [InlineData("Import-Module (Join-Path $PSScriptRoot 'Route.psm1')\n", "Get-PsaRouteStatus | Select-Object -Property Ex^Typo", "ExTypo", "Extension")]
    [InlineData("using module './Route.psm1'\n", "$route = Route\\Get-PsaRouteStatus; $route.Ex^", "Ex", "Extension")]
    [InlineData(". \"$PSScriptRoot/Route.ps1\"\n", "$route = Get-PsaRouteStatus; $route.Ex^Typo", "ExTypo", "Extension")]
    [InlineData(". \"$PSScriptRoot/Route.ps1\"\n", "Get-PsaRouteStatus | Select-Object -Property Ex^Typo", "ExTypo", "Extension")]
    public async Task CompletesVerifiedWorkspaceResultsWithoutImportingOrInvokingThem(string preamble, string query, string replaced, string expected)
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        var token = TestContext.Current.CancellationToken;
        await File.WriteAllTextAsync(files.ModulePath, Definition, token);
        await File.WriteAllTextAsync(Path.Combine(files.Root, "Route.ps1"), Definition, token);
        await using var session = new PowerShellSession("verified output", null,
            preloadBundledManagement: preamble.Contains("Join-Path", StringComparison.Ordinal));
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
