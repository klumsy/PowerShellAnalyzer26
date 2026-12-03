using System.Management.Automation;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class OutVariableCompletionTests
{
    internal const string Json = """'[{"Station":"North Beacon","Link":{"Signal dB":-38}},{"Station":"Pilot Pier","Link":{"Signal dB":-62}}]'""";
    internal const string Capture = Json + " | ConvertFrom-Json -OutVariable stations | Select-Object Station | Out-Null";
    private const string KeyCapture = Json + " | ConvertFrom-Json -AsHashtable -ov:'stations' | Out-Null";

    [Theory]
    [InlineData(Capture + "\n$stations[1].Link.Sig^Old # keep", "SigOld", "'Signal dB'")]
    [InlineData(Capture + "\n$stations[0].Link.^", "", "'Signal dB'")]
    [InlineData(Capture + "\n$stations.Cap^Old", "CapOld", "Capacity")]
    [InlineData(Capture + "\n$stations.Sta^Old", "StaOld", "Station")]
    [InlineData("'[{\"Capacity\":11}]' | ConvertFrom-Json -ov stations | Out-Null\n$stations.Cap^Old", "CapOld", "Capacity")]
    [InlineData(Capture + "\n$stations | Sort-Object -Property Sta^Old", "StaOld", "Station")]
    [InlineData(Capture + "\n$stations | Where-Object { $_.Link.Sig^Old -lt -55 }", "SigOld", "'Signal dB'")]
    [InlineData(Capture + "\nforeach ($reading in $stations) { $reading.Link.Sig^Old }", "SigOld", "'Signal dB'")]
    [InlineData(KeyCapture + "\n$stations[0]['Link']['Sig^Old']", "'SigOld'", "'Signal dB'")]
    [InlineData("$view = " + Capture + "\n$stations[0].Sta^Old", "StaOld", "Station")]
    [InlineData(Capture + "\n$report = 'draft only'\n$stations[0].Sta^Old", "StaOld", "Station")]
    [InlineData("$source = [pscustomobject]@{Station='Harbor'}\n$source | select Station -ov stations | Out-Null\n$stations[0].Sta^Old", "StaOld", "Station")]
    [InlineData(ProjectedRecordCompletionTests.Producer + "Get-StationSurvey | Select-Object -Property Link -ov stations | Out-Null\n$stations[0].Link.Sig^Old", "SigOld", "'Signal Strength'")]
    [InlineData("ConvertFrom-Csv -InputObject 'Station,Signal\nPier,-62' -ov stations | Out-Null\n$stations[0].Sig^Old", "SigOld", "Signal")]
    [InlineData(Json + " | ConvertFrom-Json -ov stations | Select-Object -First 1 -Wait | Out-Null\n$stations[1].Sta^Old", "StaOld", "Station")]
    [InlineData("'[{\"Station\":\"Alder\"},{\"Bearing\":210}]' | ConvertFrom-Json -ov stations | Out-Null\n$stations[1].Bea^Old", "BeaOld", "Bearing")]
    public async Task CompletesTheSavedOutputAtTheExactIndexOrInALaterPipeline(string draft, string replaced, string insertion)
    {
        var (source, caret) = Unmark(draft);
        var token = TestContext.Current.CancellationToken;
        await using var session = new PowerShellSession("out-variable");
        foreach (var rows in new[] { await session.CompleteEditorAsync(source, caret, token), await session.CompleteAsync(source, caret, token) })
        {
            var row = Assert.Single(rows, IsCaptured);
            Assert.Equal(insertion, row.CompletionText);
            Assert.Equal(replaced, source.Substring(row.ReplacementIndex, row.ReplacementLength));
            Assert.True(await row.SourceDiskWitness!.IsCurrentAsync(token));
        }
    }

    [Theory]
    [InlineData(Capture + "\n$stations[2].Sta^Old")]
    [InlineData(Capture + "\n$stations = @(); $stations[0].Sta^Old")]
    [InlineData(Capture + "\n$stations[0].Link = $null; $stations[0].Link.Sig^Old")]
    [InlineData(Capture + "\nSet-Variable stations 'replaced'; $stations[0].Sta^Old")]
    [InlineData(Capture + "\n$script:stations[0].Sta^Old")]
    [InlineData(Capture + "\n& { $stations[0].Sta^Old }")]
    [InlineData(Json + " | ConvertFrom-Json -OutVariable +stations | Out-Null\n$stations[0].Sta^Old")]
    [InlineData(Json + " | ConvertFrom-Json -OutVariable $name | Out-Null\n$stations[0].Sta^Old")]
    [InlineData(Json + " | ConvertFrom-Json -OutVariable script:stations | Out-Null\n$stations[0].Sta^Old")]
    [InlineData(Json + " | ConvertFrom-Json -ov stations | Select-Object Station -ov stations | Out-Null\n$stations[0].Sta^Old")]
    [InlineData(Json + " | ConvertFrom-Json -ov stations | Select-Object -First 1 | Out-Null\n$stations[1].Sta^Old")]
    [InlineData(Json + " | ConvertFrom-Json -ov stations | Select-Object @{N='Rebind'; E={ Set-Variable stations $null }} | Out-Null\n$stations[0].Sta^Old")]
    [InlineData(Json + " | ConvertFrom-Json -ov stations | ForEach-Object { $stations[0].Sta^Old }")]
    [InlineData(Json + " | ConvertFrom-Json | Select-Object Station -ov stations | Out-Null\n$stations[0].Link.Sig^Old")]
    [InlineData("function Out-Null {}; " + Capture + "\n$stations[0].Sta^Old")]
    public async Task DoesNotInferAnUnprovedOutputCapture(string draft)
    {
        var (source, caret) = Unmark(draft);
        var token = TestContext.Current.CancellationToken;
        await using var session = new PowerShellSession("out-variable-refusal");
        Assert.DoesNotContain(await session.CompleteEditorAsync(source, caret, token), IsCaptured);
        Assert.DoesNotContain(await session.CompleteAsync(source, caret, token), IsCaptured);
    }

    [Theory]
    [InlineData("config [shore].json", "{\"Link\":{\"Signal dB\":-38}}", "Get-Content -Raw -LiteralPath './config [shore].json' | ConvertFrom-Json -ov stations", ".Link.Sig^Old", "'Signal dB'")]
    [InlineData("config.psd1", "@{ Link = @{ 'Signal dB' = -38 } }", "Import-PowerShellDataFile ./config.psd1 -ov stations", "['Link']['Sig^Old']", "'Signal dB'")]
    [InlineData("config.csv", "Station,Signal\nPier,-38", "Import-Csv ./config.csv -ov stations", ".Sig^Old", "Signal")]
    public async Task WorkspaceDataCapturesRecheckTheSourceFile(string fileName, string data, string loader, string access, string insertion)
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        var token = TestContext.Current.CancellationToken;
        var path = Path.Combine(files.Root, fileName);
        await File.WriteAllTextAsync(path, data, token);
        await using var session = new PowerShellSession("out-variable-file", objectInspection: null, preloadBundledManagement: true);
        session.NativeRunspace.SessionStateProxy.Path.SetLocation(files.Root);
        var request = files.Request(loader + " | Out-Null\n$stations[0]" + access);
        var row = Assert.Single(await session.CompleteEditorAsync(request, token), IsCaptured);
        Assert.Equal(insertion, row.CompletionText);
        Assert.True(await row.SourceDiskWitness!.IsCurrentAsync(token));
        await File.WriteAllTextAsync(path, data.Replace("Signal", "Noise", StringComparison.Ordinal), token);
        Assert.False(await row.SourceDiskWitness.IsCurrentAsync(token));
        Assert.DoesNotContain(await session.CompleteEditorAsync(request, token), IsCaptured);
    }

    [Theory]
    [InlineData("\n[Example.Type, Example.Assembly]")]
    [InlineData("\n$stations[0]['A,B']")]
    [InlineData("\n$stations[0][\"$name\"]")]
    [InlineData("\nusing module './Unloaded.psm1'")]
    public void RecordSlotScreeningDoesNotHideDiscoveryOrUnsafeTokens(string suffix)
    {
        Assert.False(SourceOutputCompletion.CanParseWithInertRecordLiteral(KeyCapture + suffix));
    }

    [Fact]
    public async Task RealPowerShellReusesTheOriginalRowsAfterDiscardingThePipeline()
    {
        var (source, caret) = Unmark(Capture + "\n$stations[1].Link.Sig^Old\n$stations.GetType().Name");
        var token = TestContext.Current.CancellationToken;
        await using var session = new PowerShellSession("out-variable-native");
        var row = Assert.Single(await session.CompleteEditorAsync(source, caret, token), IsCaptured);
        var edited = source.Remove(row.ReplacementIndex, row.ReplacementLength).Insert(row.ReplacementIndex, row.CompletionText);
        var output = await ExecuteAsync(session, edited);
        Assert.Equal([-62L, "ArrayList"], output.Select(item => PSObject.AsPSObject(item!).BaseObject));
    }

    [Theory]
    [InlineData("function Out-Null { throw 'shadowed' }")]
    [InlineData("$PSDefaultParameterValues['Select-Object:Property'] = 'Different'")]
    [InlineData("$stations = @()")]
    public async Task AChangedBindingInvalidatesAnAlreadyOfferedRow(string change)
    {
        var (source, caret) = Unmark(Capture + "\n$stations[0].Sta^Old");
        var token = TestContext.Current.CancellationToken;
        await using var session = new PowerShellSession("out-variable-witness");
        var row = Assert.Single(await session.CompleteEditorAsync(source, caret, token), IsCaptured);
        Assert.True(await row.SourceDiskWitness!.IsCurrentAsync(token));
        await ExecuteAsync(session, change);
        Assert.False(await row.SourceDiskWitness.IsCurrentAsync(token));
        Assert.DoesNotContain(await session.CompleteEditorAsync(source, caret, token), IsCaptured);
    }

    internal static bool IsCaptured(CompletionItem row) => row.ToolTip.StartsWith("OutVariable ", StringComparison.Ordinal);

    private static (string Source, int Caret) Unmark(string marked)
    {
        var caret = marked.IndexOf('^');
        return (marked.Remove(caret, 1), caret);
    }

    private static async Task<IReadOnlyList<object?>> ExecuteAsync(PowerShellSession session, string script)
    {
        var token = TestContext.Current.CancellationToken;
        var events = await session.ExecuteAsync(new ExecutionRequest(script), token);
        await foreach (var item in events.ReadAllAsync(token))
        {
            Assert.True(item is not ErrorReceivedEvent, item is ErrorReceivedEvent error ? error.Text : null);
            if (item is ExecutionCompletedEvent complete) return complete.Summary.OutputObjects;
        }
        throw new InvalidOperationException("The PowerShell pipeline did not complete.");
    }
}
