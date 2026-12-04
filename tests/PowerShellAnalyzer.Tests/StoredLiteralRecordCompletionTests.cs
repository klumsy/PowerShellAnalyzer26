using System.Management.Automation;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class StoredLiteralRecordCompletionTests
{
    internal const string Source = """
        $context = [pscustomobject]@{ Name = 'Field sweep' }
        $stations = @(
            [pscustomobject]@{ Station = 'Alder'; Payload = @{ 'Signal dB' = 42 }; NorthOnly = 1 }
            [pscustomobject]@{ Station = 'Pier'; Payload = @{ 'Signal dB' = 53 }; SouthOnly = 1 }
        )
        $labels = [pscustomobject]@{ Region = 'Harbor' }

        """;

    [Theory]
    [InlineData("$stations | Select-Object -Property Sta^Old", "StaOld", "Station")]
    [InlineData("$stations | Sort-Object Station | Group-Object -Property Sta^Old", "StaOld", "Station")]
    [InlineData("$stations | Where-Object { $_.Payload.Sig^Old -gt 40 }", "SigOld", "'Signal dB'")]
    [InlineData("$stations | ForEach-Object { $_.Payload['Sig^Old'] }", "'SigOld'", "'Signal dB'")]
    [InlineData("foreach ($reading in $stations) { $reading.Payload.Sig^Old }", "SigOld", "'Signal dB'")]
    [InlineData("foreach ($reading in ($stations | Sort-Object Station)) { $reading.Sta^Old }", "StaOld", "Station")]
    public async Task UnexecutedLiteralArraysSupplyPipelineAndLoopFieldsOnBothSurfaces(string tail, string replaced, string insertion)
    {
        var (draft, caret) = Unmark(Source + tail);
        var token = TestContext.Current.CancellationToken;
        await using var session = new PowerShellSession("stored-literal-records");
        foreach (var matches in new[] { await session.CompleteEditorAsync(draft, caret, token), await session.CompleteAsync(draft, caret, token) })
        {
            var item = Assert.Single(matches, row => IsStoredRecord(row) && row.CompletionText == insertion);
            Assert.Equal(replaced, draft.Substring(item.ReplacementIndex, item.ReplacementLength));
            Assert.True(await item.SourceDiskWitness!.IsCurrentAsync(token));
        }
        Assert.Null(session.NativeRunspace.SessionStateProxy.GetVariable("stations"));
    }

    [Theory]
    [InlineData("$row = [pscustomobject]@{ Signal = 42 }; $row | Measure-Object -Property Sig^")]
    [InlineData("$row = [pscustomobject]@{ Signal = 42 }, [pscustomobject]@{ Signal = 53 }; foreach ($item in $row) { $item.Sig^ }")]
    public async Task ScalarsAndCommaArraysUseTheSameStaticProof(string source)
    {
        var (draft, caret) = Unmark(source);
        await using var session = new PowerShellSession("stored-literal-records-forms");
        Assert.Contains(await session.CompleteEditorAsync(draft, caret, TestContext.Current.CancellationToken),
            item => IsStoredRecord(item) && item.CompletionText == "Signal");
    }

    [Theory]
    [InlineData("$stations | Select-Object Nor^Old")]
    [InlineData("$stations[0] = [pscustomobject]@{ Elsewhere = 2 }; $stations | Select-Object Sta^Old")]
    [InlineData("$stations = @(Get-Something); $stations | Select-Object Sta^Old")]
    [InlineData("$stations = @([pscustomobject]@{ Station = $(Get-Something) }); $stations | Select-Object Sta^Old")]
    [InlineData("[object[]] $stations = @(); $stations = @([pscustomobject]@{ Station = 'Typed' }); $stations | Select-Object Sta^Old")]
    [InlineData("function Select-Object {}; $stations | Select-Object Sta^Old")]
    [InlineData("$stations | Select-Object -InputObject 'different' -Property Sta^Old")]
    [InlineData("foreach ($reading in $stations) { $reading = 'different'; $reading.Pa^Old }")]
    public async Task DoesNotInventFieldsFromIndividualRowsOrUnverifiedValues(string tail)
    {
        var (draft, caret) = Unmark(Source + tail);
        await using var session = new PowerShellSession("stored-literal-records-refusal");
        Assert.DoesNotContain(await session.CompleteEditorAsync(draft, caret, TestContext.Current.CancellationToken), IsStoredRecord);
    }

    [Fact]
    public async Task AcceptedLoopFieldExecutesCorrectlyAndTheWitnessRetiresWhenTheVariableBecomesLive()
    {
        var (draft, caret) = Unmark(Source + "foreach ($reading in $stations) { $reading.Payload.Sig^Old }");
        var token = TestContext.Current.CancellationToken;
        await using var session = new PowerShellSession("stored-literal-records-execute");
        var item = Assert.Single(await session.CompleteEditorAsync(draft, caret, token), IsStoredRecord);
        var accepted = draft.Remove(item.ReplacementIndex, item.ReplacementLength).Insert(item.ReplacementIndex, item.CompletionText);
        var events = await session.ExecuteAsync(new ExecutionRequest(accepted), token);
        ExecutionSummary? summary = null;
        await foreach (var itemEvent in events.ReadAllAsync(token))
        {
            Assert.IsNotType<ErrorReceivedEvent>(itemEvent);
            if (itemEvent is ExecutionCompletedEvent result) summary = result.Summary;
        }
        Assert.NotNull(summary);
        Assert.Equal([42, 53], summary.OutputObjects.Select(row => Assert.IsType<int>(row is PSObject wrapper ? wrapper.BaseObject : row)));
        Assert.False(await item.SourceDiskWitness!.IsCurrentAsync(token));
        Assert.DoesNotContain(await session.CompleteEditorAsync(draft, caret, token), IsStoredRecord);
    }

    internal static bool IsStoredRecord(CompletionItem row) => row.ToolTip.Contains(": literal draft records\n", StringComparison.Ordinal);

    private static (string Draft, int Caret) Unmark(string source)
    {
        var caret = source.IndexOf('^');
        return (source.Remove(caret, 1), caret);
    }
}
