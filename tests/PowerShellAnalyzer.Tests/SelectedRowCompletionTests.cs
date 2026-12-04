using System.Management.Automation;
using System.Management.Automation.Language;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class SelectedRowCompletionTests
{
    [Theory]
    [InlineData("-First 3 -Last 3")]
    [InlineData("-First 5 -Last 5")]
    [InlineData("-Skip 2 -First 2 -Last 2")]
    [InlineData("-Skip 2 -Last 2")]
    [InlineData("-Skip 2 -First 0 -Last 2")]
    [InlineData("-First 0")]
    [InlineData("-Last 0")]
    [InlineData("-Skip 1 -SkipLast 2")]
    [InlineData("-SkipLast 15")]
    [InlineData("-Index 4,1,1,7,20")]
    [InlineData("-SkipIndex 4,1,1,20")]
    [InlineData("-First 2147483647 -Last 2147483647")]
    public async Task LiteralRowPlanMatchesEmbeddedPowerShell(string options)
    {
        var source = "0..7 | Microsoft.PowerShell.Utility\\Select-Object " + options;
        var ast = Parser.ParseInput(source, out _, out var errors);
        Assert.Empty(errors);
        var command = Assert.IsType<CommandAst>(ast.Find(node => node is CommandAst, false));
        Assert.True(CalculatedPipelineCompletion.TryReadSelectArguments(command, out var selection));
        await using var session = new PowerShellSession("row-selection-runtime");
        var actual = await Execute(session, source, TestContext.Current.CancellationToken);
        Assert.Equal(actual, selection.Rows.SelectIndexes(8));
        Assert.Equal(actual.Length, selection.Rows.Maximum(8));
        Assert.InRange(selection.Rows.Maximum(int.MaxValue), 0, int.MaxValue);
    }

    [Theory]
    [InlineData("($stations | Select-Object -First 1).Nor^Old", "NorOld", "NorthOnly")]
    [InlineData("$stations | Select-Object -Last 1 | Sort-Object Sou^Old", "SouOld", "SouthOnly")]
    [InlineData("$sample = @($stations | Select-Object -Index 1,1,15); $sample[0].Sou^Old", "SouOld", "SouthOnly")]
    [InlineData("$sample = $stations | Select-Object -SkipIndex 0; $sample.Sou^Old", "SouOld", "SouthOnly")]
    [InlineData("$sample = @($stations | Select-Object -Index 1); foreach ($item in $sample) { $item.Sou^Old }", "SouOld", "SouthOnly")]
    [InlineData("$stations | Select-Object -Skip 1 | Select-Object -First 1 | Select-Object Sou^Old", "SouOld", "SouthOnly")]
    [InlineData("$stations | Select-Object -Property '*Only' | Select-Object -Index 1 | Select-Object Sou^Old", "SouOld", "SouthOnly")]
    [InlineData("($stations | Select-Object -Index 1).Payload.Sig^Old", "SigOld", "'Signal dB'")]
    [InlineData("@([pscustomobject]@{ NorthOnly = 1 }; [pscustomobject]@{ SouthOnly = 2 }) | Select-Object -Index 1 | Select-Object Sou^Old", "SouOld", "SouthOnly")]
    public async Task BothSurfacesOfferFieldsFromTheProvenRows(string tail, string replaced, string expected)
    {
        var (draft, caret) = Draft(tail);
        var token = TestContext.Current.CancellationToken;
        await using var session = new PowerShellSession("selected-row-fields");
        foreach (var candidates in new[] { await session.CompleteEditorAsync(draft, caret, token), await session.CompleteAsync(draft, caret, token) })
        {
            var item = Assert.Single(candidates, row => row.SourceDiskWitness is not null && row.CompletionText == expected);
            Assert.Equal(replaced, draft.Substring(item.ReplacementIndex, item.ReplacementLength));
            Assert.True(await item.SourceDiskWitness!.IsCurrentAsync(token));
        }
        Assert.Null(session.NativeRunspace.SessionStateProxy.GetVariable("stations"));
    }

    [Theory]
    [InlineData("$stations | Sort-Object Station | Select-Object -First 1 | Select-Object Nor^Old")]
    [InlineData("$stations | Where-Object { $_.Station } | Select-Object -Index 1 | Select-Object Sou^Old")]
    [InlineData("$stations | Select-Object -Unique | Select-Object -Last 1 | Select-Object Sou^Old")]
    [InlineData("$row = 0; $stations | Select-Object -Index $row | Select-Object Nor^Old")]
    [InlineData("$stations | Select-Object -InputObject 'other' -First 1 | Select-Object Nor^Old")]
    [InlineData("function Select-Object {}; $stations | Select-Object -First 1 | Select-Object Nor^Old")]
    [InlineData("$stations | Select-Object -SkipIndex 0,1 | Select-Object Sta^Old")]
    [InlineData("$sample = @($stations | Select-Object -First 1); $sample[1].Nor^Old")]
    [InlineData("$stations[0] = [pscustomobject]@{ NorthOnly = 2 }; $sample = @($stations | Select-Object -First 1); $sample[0].Nor^Old")]
    public async Task DeclinesUnprovenPositions(string tail)
    {
        var (draft, caret) = Draft(tail);
        await using var session = new PowerShellSession("selected-row-refusal");
        Assert.DoesNotContain(await session.CompleteEditorAsync(draft, caret, TestContext.Current.CancellationToken), IsSelected);
    }

    [Fact]
    public async Task AcceptedNestedFieldExecutesAndSourceBindingChangesRetireTheOffer()
    {
        var (draft, caret) = Draft("$sample = @($stations | Select-Object -Index 1); $sample[0].Payload.Sig^Old");
        var token = TestContext.Current.CancellationToken;
        await using var session = new PowerShellSession("selected-row-accept");
        var item = Assert.Single(await session.CompleteEditorAsync(draft, caret, token), IsSelected);
        var accepted = draft.Remove(item.ReplacementIndex, item.ReplacementLength).Insert(item.ReplacementIndex, item.CompletionText);
        var actual = await Execute(session, accepted, token);
        Assert.Equal([53], actual);
        Assert.False(await item.SourceDiskWitness!.IsCurrentAsync(token));
    }

    internal static bool IsSelected(CompletionItem row) => row.SourceDiskWitness is not null &&
        row.ToolTip.Contains("Selected row output", StringComparison.Ordinal);

    private static (string Text, int Caret) Draft(string tail) =>
        (StoredLiteralRecordCompletionTests.Source + tail.Replace("^", "", StringComparison.Ordinal),
            StoredLiteralRecordCompletionTests.Source.Length + tail.IndexOf('^'));

    private static async Task<int[]> Execute(PowerShellSession session, string source, CancellationToken token)
    {
        var events = await session.ExecuteAsync(new ExecutionRequest(source), token);
        ExecutionSummary? summary = null;
        await foreach (var item in events.ReadAllAsync(token))
        {
            Assert.IsNotType<ErrorReceivedEvent>(item);
            if (item is ExecutionCompletedEvent result) summary = result.Summary;
        }
        Assert.NotNull(summary);
        return summary.OutputObjects.Select(value => Assert.IsType<int>(value is PSObject wrapper ? wrapper.BaseObject : value)).ToArray();
    }
}
