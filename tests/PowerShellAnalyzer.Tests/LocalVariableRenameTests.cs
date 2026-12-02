using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Application.Services;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class LocalVariableRenameTests
{
    [Fact]
    public async Task RewritesOnlyTheNamesOfPlainScopedBracedAndSplattedUses()
    {
        var script = """
            $reading = 'caller'
            function Show-Reading {
                [hashtable]$local:reading = @{ InputObject = 'ready' }
                if ($true) { $READING += @{ NoEnumerate = $true } }
                "Current: ${reading} / $private:ReAdInG"
                Write-Output @Reading
                '$reading' # $reading
                $global:reading
            }
            function Other { $reading = 8; $reading }
            """.ReplaceLineEndings("\r\n");
        var origin = Source(script);
        var analysis = await AnalyzeAsync(origin, "$local:reading", "reportArgs");
        var matches = Assert.IsType<WorkspaceReferences>(analysis.References);
        Assert.Equal("reading", matches.Name);
        Assert.Equal(["reading", "READING", "reading", "ReAdInG", "Reading"],
            matches.Entries.Select(site => script.Substring(site.Offset, site.Length)));
        var change = WorkspaceReplacement.ComposeRename(origin, matches.Entries, matches.Name, "reportArgs");
        Assert.NotNull(change);
        Assert.Equal(5, change.Edits.Count);
        Assert.Equal(script.Replace("$local:reading", "$local:reportArgs").Replace("$READING", "$reportArgs")
            .Replace("${reading}", "${reportArgs}").Replace("$private:ReAdInG", "$private:reportArgs").Replace("@Reading", "@reportArgs"),
            change.Updated);
        Assert.Equal(4, change.Lines.Count);
    }

    [Theory]
    [InlineData("function Measure-X($reading) { $reading = 1; $reading }", "parameter")]
    [InlineData("function Measure-X { param($reading); $reading = 1 }", "parameter")]
    [InlineData("function Measure-X { $reading = 1; param-not-real -OutV:old }", "dynamic")]
    [InlineData("function Measure-X { $reading = 1; Write-Output -ov old }", "dynamic")]
    [InlineData("function Measure-X { $reading = 1; $argsToPass = @{ OutVariable = 'reading'; InputObject = 2 }; Write-Output @argsToPass }", "dynamic")]
    [InlineData("function Measure-X { $reading = 1; 2 | Tee-Object -Variable reading }", "dynamic")]
    [InlineData("New-Variable reading -Option AllScope; function Measure-X { $reading = 1 }", "shared across scopes")]
    [InlineData("function Measure-X { $reading = 1; Microsoft.PowerShell.Utility\\Get-Variable reading }", "dynamic")]
    [InlineData("function Measure-X { $reading = 1; Get-Item 'Variable:reading' }", "dynamic")]
    [InlineData("function Measure-X { $reading = 1; ${variable:reading} }", "dynamic")]
    [InlineData("function Measure-X { $reading = 1; $ExecutionContext.SessionState.PSVariable.Get('reading') }", "dynamic")]
    [InlineData("function Measure-X { $reading = 1; & { $reading } }", "dynamic")]
    [InlineData("function Measure-X { $reading = 1; 1 | ForEach-Object { $using:reading } }", "nested")]
    [InlineData("function Measure-X { $reading = 1; 1 | ForEach-Object { $reading } }", "nested")]
    [InlineData("function Measure-X { $reading = 1; }; . Measure-X", "dot-invoked")]
    [InlineData("function Measure-X { $reading = 1; Show-Other }; function Show-Other { $reading }", "Another function")]
    [InlineData("function Measure-X { $reading = 1; $REPORTARGS = 2 }", "already used")]
    [InlineData("function Measure-X { $reading = $reading + 1 }", "before using")]
    [InlineData("function Measure-X { $reading; $reading = 1 }", "before using")]
    [InlineData("function Measure-X { if ($true) { $reading = 1 }; $reading }", "before using")]
    [InlineData("function Measure-X { foreach ($reading in 1..2) { $reading } }", "before using")]
    [InlineData("function Measure-X { process { $reading = 1; $reading } }", "inside a function")]
    [InlineData("$reading = 1; $reading", "inside a function")]
    [InlineData("function Measure-X { $reading = 1", "parse errors")]
    public async Task RefusesIncompleteOrAmbiguousRenames(string script, string message)
    {
        var analysis = await AnalyzeAsync(Source(script), "$reading", "reportArgs");
        Assert.Null(analysis.References);
        Assert.Contains(message, analysis.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("$reportArgs")]
    [InlineData("env:reportArgs")]
    [InlineData("with space")]
    [InlineData("1reading")]
    [InlineData("Error")]
    [InlineData("PSHOME")]
    [InlineData("MyInvocation")]
    [InlineData("Reading")]
    public async Task RefusesNamesThatCouldChangePowerShellBinding(string name)
    {
        var analysis = await AnalyzeAsync(Source("function Measure-X { $reading = 1; $reading }"), "$reading", name);
        Assert.Null(analysis.References);
    }

    [Fact]
    public async Task DoesNotParseAfterCancellation()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => PowerShellScriptParseService.AnalyzeSourceVariableRenameAsync(
            Source("function Measure-X { $reading = 1 }"), 23, "reportArgs", cancellation.Token));
    }

    [Fact]
    public async Task PreservesTheRunningPipelineAndIndependentFunction()
    {
        var script = """
            function Invoke-Report {
                $reading = @{ InputObject = 14 }
                "Reading: $($reading.InputObject)"
                Write-Output @reading
            }
            function Get-Independent { $reading = 25; $reading }
            Invoke-Report
            Get-Independent
            """;
        var source = Source(script);
        var parsed = await AnalyzeAsync(source, "$reading", "reportArgs");
        var matches = Assert.IsType<WorkspaceReferences>(parsed.References);
        var change = WorkspaceReplacement.ComposeRename(source, matches.Entries, matches.Name, "reportArgs");
        Assert.NotNull(change);

        var original = await PipeAsync(script);
        Assert.Equal(["Reading: 14", "14", "25"], original);
        Assert.Equal(original, await PipeAsync(change.Updated));

        static async Task<string[]> PipeAsync(string text)
        {
            using var runspace = System.Management.Automation.Runspaces.RunspaceFactory.CreateRunspace(
                System.Management.Automation.Runspaces.InitialSessionState.CreateDefault2());
            runspace.Open();
            using var pipeline = System.Management.Automation.PowerShell.Create();
            pipeline.Runspace = runspace;
            var outputs = await pipeline.AddScript(text).InvokeAsync();
            Assert.Empty(pipeline.Streams.Error);
            return outputs.Select(item => item.ToString()).ToArray();
        }
    }

    private static WorkspaceSource Source(string script) => new(null, "Untitled.ps1", script, new("Untitled.ps1", null, script, true));

    private static Task<WorkspaceRenameAnalysis> AnalyzeAsync(WorkspaceSource source, string marker, string name) =>
        PowerShellScriptParseService.AnalyzeSourceVariableRenameAsync(source, source.Text.IndexOf(marker, StringComparison.Ordinal) + 2,
            name, TestContext.Current.CancellationToken);
}
