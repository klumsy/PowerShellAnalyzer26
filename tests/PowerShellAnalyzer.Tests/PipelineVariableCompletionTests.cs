using System.Management.Automation;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class PipelineVariableCompletionTests
{
    internal const string Json = """'{"Station":"North Beacon","Link":{"Signal dB":-38}}'""";
    internal const string MappedPipeline = Json +
        " | ConvertFrom-Json -PipelineVariable station | Select-Object Station | ForEach-Object -Process " +
        "{ [pscustomobject]@{ Station = $_.Station; SignalDb = $station.Link.";

    [Theory]
    [InlineData(MappedPipeline + "Sig^Old } } # keep", "SigOld", "'Signal dB'")]
    [InlineData(Json + " | ConvertFrom-Json -AsHashtable -pv:'station' | ForEach-Object { $station['Link']['Sig^Old'] }", "'SigOld'", "'Signal dB'")]
    [InlineData(Json + " | ConvertFrom-Json -pv station | Sort-Object -Property Station | Where-Object { $station.Link.Sig^Old -lt 0 }", "SigOld", "'Signal dB'")]
    [InlineData(Json + " | ConvertFrom-Json -pv station | ForEach-Object { $station.Link.^ }", "", "'Signal dB'")]
    [InlineData("[pscustomobject]@{Station='Pier'; Link=[pscustomobject]@{Signal=-39}} | select -Property Station,Link -PV report | foreach { $report.Link.Sig^Old }", "SigOld", "Signal")]
    [InlineData(ProjectedRecordCompletionTests.Producer + "Get-StationSurvey | Select-Object -Property Link -PV report | Select-Object -ExpandProperty Link | ForEach-Object { $report.Link.Sig^Old }", "SigOld", "'Signal Strength'")]
    [InlineData("$rows = [pscustomobject]@{Signal=-39}\n$rows | Select-Object -First 1 -PV station | ForEach-Object { $station.Sig^Old }", "SigOld", "Signal")]
    public async Task CompletesTheCapturedRowShapeOnBothInputSurfaces(string draft, string replaced, string insertion)
    {
        var (source, caret) = Unmark(draft);
        var token = TestContext.Current.CancellationToken;
        await using var session = new PowerShellSession("pipeline-variable");
        foreach (var candidates in new[] { await session.CompleteEditorAsync(source, caret, token), await session.CompleteAsync(source, caret, token) })
        {
            var row = Assert.Single(candidates, IsPipelineVariable);
            Assert.Equal(insertion, row.CompletionText);
            Assert.Equal(replaced, source.Substring(row.ReplacementIndex, row.ReplacementLength));
            Assert.True(await row.SourceDiskWitness!.IsCurrentAsync(token));
        }
    }

    [Theory]
    [InlineData(Json + " | ConvertFrom-Json -pv station | Select-Object Station; $station.Link.Sig^Old")]
    [InlineData(Json + " | ConvertFrom-Json -pv $name | ForEach-Object { $station.Link.Sig^Old }")]
    [InlineData(Json + " | ConvertFrom-Json -pv station | Select-Object Station -pv station | ForEach-Object { $station.Link.Sig^Old }")]
    [InlineData(Json + " | ConvertFrom-Json -pv station | Select-Object Station @options | ForEach-Object { $station.Link.Sig^Old }")]
    [InlineData(Json + " | ConvertFrom-Json -pv station | Select-Object @{N='Station'; E={ $station = $null }} | ForEach-Object { $station.Link.Sig^Old }")]
    [InlineData(Json + " | ConvertFrom-Json -pv station | Where-Object { $station = $null; $true } | ForEach-Object { $station.Link.Sig^Old }")]
    [InlineData(Json + " | ConvertFrom-Json -pv station | ForEach-Object { $station = $null; $station.Link.Sig^Old }")]
    [InlineData(Json + " | ConvertFrom-Json -pv station | ForEach-Object { [pscustomobject]@{ A = $(Set-Variable station $null); B = $station.Link.Sig^Old } }")]
    [InlineData(Json + " | ConvertFrom-Json -pv station | ForEach-Object { [pscustomobject]@{ A = $station.Link.Sig^Old; B = $(Set-Variable station $null) } }")]
    [InlineData(Json + " | ConvertFrom-Json -pv station | ForEach-Object { $script:station.Link.Sig^Old }")]
    [InlineData(Json + " | ConvertFrom-Json -pv station | ForEach-Object { 1 | ForEach-Object { $station.Link.Sig^Old } }")]
    [InlineData(Json + " | ConvertFrom-Json | Select-Object Station -pv station | ForEach-Object { $station.Link.Sig^Old }")]
    [InlineData("function ForEach-Object {}; " + MappedPipeline + "Sig^Old } }")]
    public async Task UnprovenOrRetiredCapturesDoNotSupplyRows(string draft)
    {
        var (source, caret) = Unmark(draft);
        var token = TestContext.Current.CancellationToken;
        await using var session = new PowerShellSession("pipeline-variable-refusal");
        Assert.DoesNotContain(await session.CompleteEditorAsync(source, caret, token), IsPipelineVariable);
        Assert.DoesNotContain(await session.CompleteAsync(source, caret, token), IsPipelineVariable);
    }

    [Fact]
    public async Task AcceptedFieldWorksNativelyAndTheVariableExpiresAfterThePipeline()
    {
        var (source, caret) = Unmark(MappedPipeline + "Sig^Old } }; Test-Path Variable:station");
        var token = TestContext.Current.CancellationToken;
        await using var session = new PowerShellSession("pipeline-variable-native");
        var row = Assert.Single(await session.CompleteEditorAsync(source, caret, token), IsPipelineVariable);
        var edited = source.Remove(row.ReplacementIndex, row.ReplacementLength).Insert(row.ReplacementIndex, row.CompletionText);
        var output = await ExecuteAsync(session, edited);
        Assert.Equal(2, output.Count);
        var report = PSObject.AsPSObject(output[0]!);
        Assert.Equal("North Beacon", report.Properties["Station"].Value);
        Assert.Equal(-38L, report.Properties["SignalDb"].Value);
        Assert.False(Assert.IsType<bool>(PSObject.AsPSObject(output[1]!).BaseObject));
    }

    [Theory]
    [InlineData("Set-Alias select Measure-Object -Force -Option AllScope")]
    [InlineData("Set-Alias foreach Measure-Object -Force -Option AllScope")]
    [InlineData("$PSDefaultParameterValues['Select-Object:Property'] = 'Different'")]
    [InlineData("$station = [pscustomobject]@{Signal = 0}")]
    public async Task BindingChangesRetireAnAlreadyOfferedField(string change)
    {
        var (source, caret) = Unmark(Json + " | ConvertFrom-Json -pv station | select Station | foreach { $station.Link.Sig^Old }");
        var token = TestContext.Current.CancellationToken;
        await using var session = new PowerShellSession("pipeline-variable-witness");
        var row = Assert.Single(await session.CompleteEditorAsync(source, caret, token), IsPipelineVariable);
        var witness = row.SourceDiskWitness!;
        Assert.True(await witness.IsCurrentAsync(token));
        await ExecuteAsync(session, change);
        Assert.False(await witness.IsCurrentAsync(token));
        Assert.DoesNotContain(await session.CompleteEditorAsync(source, caret, token), IsPipelineVariable);
    }

    internal static bool IsPipelineVariable(CompletionItem row) =>
        row.ToolTip.StartsWith("Pipeline variable output:", StringComparison.Ordinal);

    private static (string Source, int Caret) Unmark(string marked)
    {
        var caret = marked.IndexOf('^');
        return (marked.Remove(caret, 1), caret);
    }

    private static async Task<IReadOnlyList<object?>> ExecuteAsync(PowerShellSession session, string text)
    {
        var token = TestContext.Current.CancellationToken;
        var events = await session.ExecuteAsync(new ExecutionRequest(text), token);
        await foreach (var evt in events.ReadAllAsync(token))
        {
            Assert.True(evt is not ErrorReceivedEvent, evt is ErrorReceivedEvent error ? error.Text : null);
            if (evt is ExecutionCompletedEvent completed) return completed.Summary.OutputObjects;
        }
        throw new InvalidOperationException("PowerShell did not complete.");
    }
}
