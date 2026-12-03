using System.Management.Automation;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class ProjectedRecordCompletionTests
{
    internal const string Producer = """
        function Get-StationSurvey {
            [pscustomobject]@{
                Name = 'Alder'
                Link = [pscustomobject]@{ 'Signal Strength' = -38; Band = 'VHF' }
                Samples = @(
                    [pscustomobject]@{ Reading = 31; Unit = 'dB'; First = 1 }
                    [pscustomobject]@{ Reading = 42; Unit = 'dB'; Second = 2 }
                )
            }
        }

        """;

    [Theory]
    [InlineData("(Get-StationSurvey | Select-Object Name,Link).Link.Sig^Old", "SigOld", "'Signal Strength'")]
    [InlineData("(Get-StationSurvey | Select-Object -Property L*).Link.Sig^Old", "SigOld", "'Signal Strength'")]
    [InlineData("(Get-StationSurvey | Select-Object -ExcludeProperty N*,Samples).Link.Sig^Old", "SigOld", "'Signal Strength'")]
    [InlineData("(Get-StationSurvey | Select-Object -Property * -ExcludeProperty N*).Samples[1].Sec^Old", "SecOld", "Second")]
    [InlineData("(Get-StationSurvey | Select-Object @{N='Stats'; E={$_.Link}}).Stats.Sig^Old", "SigOld", "'Signal Strength'")]
    [InlineData("(Get-StationSurvey | Select-Object @{Label='Stats'; Expression='Link'}).Stats.Sig^Old", "SigOld", "'Signal Strength'")]
    [InlineData("(Get-StationSurvey | Select-Object @{Name='Example'; E={$PSItem.Samples[0]}}).Example.Fir^Old", "FirOld", "First")]
    [InlineData("(Get-StationSurvey | Select-Object -ExpandProperty Link).Sig^Old", "SigOld", "'Signal Strength'")]
    [InlineData("(Get-StationSurvey | Select-Object -ExpandProperty Samples)[1].Rea^Old", "ReaOld", "Reading")]
    [InlineData("(Get-StationSurvey | Select-Object Name,Link | Group-Object Name)[0].Group[0].Link.Sig^Old", "SigOld", "'Signal Strength'")]
    [InlineData("(Get-StationSurvey | Select-Object -ExpandProperty Samples | Select-Object -First 1 -Property Reading).Rea^Old", "ReaOld", "Reading")]
    [InlineData("foreach ($sample in Get-StationSurvey | Select-Object -ExpandProperty Samples) { $sample.Rea^Old }", "ReaOld", "Reading")]
    [InlineData("$selected = Get-StationSurvey | Select-Object -Property Link\n($selected | Select-Object -ExpandProperty Link).Sig^Old", "SigOld", "'Signal Strength'")]
    [InlineData("Get-StationSurvey | Select-Object -ExpandProperty Samples | Sort-Object -Property Rea^Old", "ReaOld", "Reading")]
    public async Task ProjectsStoredFieldsAcrossStagesWithoutExecution(string draft, string replaced, string insertion)
    {
        var (source, caret) = Unmark(Producer + draft);
        var token = TestContext.Current.CancellationToken;
        await using var session = new PowerShellSession("projected-record");
        foreach (var rows in new[] { await session.CompleteEditorAsync(source, caret, token), await session.CompleteAsync(source, caret, token) })
        {
            var row = Assert.Single(rows, candidate => IsProjectedOrGrouped(candidate) && candidate.CompletionText == insertion);
            Assert.Equal(replaced, source.Substring(row.ReplacementIndex, row.ReplacementLength));
            Assert.True(await row.SourceDiskWitness!.IsCurrentAsync(token));
        }
    }

    [Theory]
    [InlineData("(Get-StationSurvey | Select-Object Name).Link.Sig^Old")]
    [InlineData("(Get-StationSurvey | Select-Object * -ExcludeProperty Li*).Link.Sig^Old")]
    [InlineData("(Get-StationSurvey | Select-Object -ExpandProperty Samples)[1].Fir^Old")]
    [InlineData("(Get-StationSurvey | Select-Object -ExpandProperty Samples)[2].Rea^Old")]
    [InlineData("(Get-StationSurvey | Select-Object -First 1 -ExpandProperty Samples)[2].Rea^Old")]
    [InlineData("(Get-StationSurvey | Select-Object -ExpandProperty Samples | Select-Object -First 1)[1].Rea^Old")]
    [InlineData("(Get-StationSurvey | Select-Object -First 0 -Property Link).Link.Sig^Old")]
    [InlineData("(Get-StationSurvey | Select-Object -Property Name -ExpandProperty Link).Sig^Old")]
    [InlineData("(Get-StationSurvey | Select-Object -ExpandProperty L*).Sig^Old")]
    [InlineData("(Get-StationSurvey | Select-Object -InputObject @{} -Property Link).Link.Sig^Old")]
    [InlineData("(Get-StationSurvey | Select-Object @{N='Stats'; E={$_.Link.Remove('Band'); $_.Link}}).Stats.Sig^Old")]
    [InlineData("(Get-StationSurvey | Select-Object Link, @{N='Other'; E={ Set-Variable _ 'new' }}).Link.Sig^Old")]
    [InlineData("function Select-Object {}; (Get-StationSurvey | Select-Object Link).Link.Sig^Old")]
    public async Task UnsupportedOrLostFieldsDoNotOfferInferredNestedRows(string draft)
    {
        var (source, caret) = Unmark(Producer + draft);
        var token = TestContext.Current.CancellationToken;
        await using var session = new PowerShellSession("projected-no-proof");
        Assert.DoesNotContain(await session.CompleteEditorAsync(source, caret, token), IsProjectedOrGrouped);
        Assert.DoesNotContain(await session.CompleteAsync(source, caret, token), IsProjectedOrGrouped);
    }

    [Fact]
    public async Task NativePowerShellReadsTheAcceptedAliasAndExpandsBothItems()
    {
        var (source, caret) = Unmark(Producer + """
            (Get-StationSurvey | Select-Object @{N='Stats'; E={$_.Link}}).Stats.Sig^Old
            Get-StationSurvey | Select-Object -ExpandProperty Samples | Select-Object -ExpandProperty Reading
            """);
        var token = TestContext.Current.CancellationToken;
        await using var session = new PowerShellSession("projected-native");
        var row = Assert.Single(await session.CompleteEditorAsync(source, caret, token), IsProjected);
        Assert.Equal("'Signal Strength'", row.CompletionText);
        var accepted = source.Remove(row.ReplacementIndex, row.ReplacementLength).Insert(row.ReplacementIndex, row.CompletionText);
        var result = await ExecuteAsync(session, accepted);
        Assert.Equal([-38, 31, 42], result.Select(value => (int)PSObject.AsPSObject(value!).BaseObject));
    }

    [Theory]
    [InlineData("Select-Object -Property link", ".Link", "17")]
    [InlineData("Select-Object -ExpandProperty link", "", "17")]
    [InlineData("Select-Object @{N='Stats'; E='link'}", ".Stats", "17")]
    [InlineData("Select-Object @{N='Stats'; E={$_.link}}", ".Stats", null)]
    public async Task LiteralHashtableSelectorsRespectNativeCaseRules(string stage, string member, string? expected)
    {
        var (source, caret) = Unmark("('{\"Link\":{\"Signal Strength\":17}}' | ConvertFrom-Json -AsHashtable | " + stage + ")" + member + ".Sig^Old");
        var token = TestContext.Current.CancellationToken;
        await using var session = new PowerShellSession("projected-dictionary");
        var rows = await session.CompleteEditorAsync(source, caret, token);
        if (expected is null)
        {
            Assert.DoesNotContain(rows, IsProjected);
            Assert.Null(Assert.Single(await ExecuteAsync(session, source.Replace("SigOld", "'Signal Strength'", StringComparison.Ordinal))));
        }
        else
        {
            var row = Assert.Single(rows, IsProjected);
            var accepted = source.Remove(row.ReplacementIndex, row.ReplacementLength).Insert(row.ReplacementIndex, row.CompletionText);
            var output = Assert.Single(await ExecuteAsync(session, accepted));
            Assert.Equal(expected, PSObject.AsPSObject(output!).BaseObject.ToString());
        }
    }

    [Theory]
    [InlineData("function Select-Object { throw 'must not run' }")]
    [InlineData("$PSDefaultParameterValues['Select-Object:ExcludeProperty'] = 'L*'")]
    public async Task NewSelectionBindingsRetirePreviouslySuggestedFields(string change)
    {
        var (source, caret) = Unmark(Producer + "(Get-StationSurvey | Select-Object Link).Link.Sig^Old");
        var token = TestContext.Current.CancellationToken;
        await using var session = new PowerShellSession("projected-witness");
        var row = Assert.Single(await session.CompleteEditorAsync(source, caret, token), IsProjected);
        Assert.True(await row.SourceDiskWitness!.IsCurrentAsync(token));
        await ExecuteAsync(session, change);
        Assert.False(await row.SourceDiskWitness.IsCurrentAsync(token));
        Assert.DoesNotContain(await session.CompleteEditorAsync(source, caret, token), IsProjected);
    }

    internal static bool IsProjected(CompletionItem item) => item.ToolTip.StartsWith("Projected record output:", StringComparison.Ordinal);
    private static bool IsProjectedOrGrouped(CompletionItem item) => IsProjected(item) || GroupedRecordCompletionTests.IsGroup(item);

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
