using System.Management.Automation;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class MappedRecordCompletionTests
{
    internal const string Producer = ProjectedRecordCompletionTests.Producer;
    private const string Map = "ForEach-Object { [pscustomobject]@{ Stats = $_.Link; Samples = $_.Samples } }";
    private const string Literal = "@([pscustomobject]@{ Link = @{ 'Signal Strength' = -38 } }; [pscustomobject]@{ Link = @{ 'Signal Strength' = -42 } })";
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("(Get-StationSurvey | MAP).Stats.Sig^Old", "SigOld", "'Signal Strength'")]
    [InlineData("(Get-StationSurvey | MAP).Samples[1].Sec^Old", "SecOld", "Second")]
    [InlineData("(Get-StationSurvey | MAP | Select-Object Stats).Stats.Sig^Old", "SigOld", "'Signal Strength'")]
    [InlineData("foreach ($row in Get-StationSurvey | MAP) { $row.Stats.Sig^Old }", "SigOld", "'Signal Strength'")]
    [InlineData("(Get-StationSurvey | MAP | Select-Object -ExpandProperty Samples)[1].Rea^Old", "ReaOld", "Reading")]
    [InlineData("(Get-StationSurvey | Select-Object Link | ForEach-Object -Process:{ [pscustomobject]@{ Survey = @{ Stats = $PSItem.Link } } }).Survey['Stats'].Sig^Old", "SigOld", "'Signal Strength'")]
    [InlineData("(Get-StationSurvey | % { [pscustomobject]@{ Pack = @([pscustomobject]@{ Zone = 'Harbor' }; $_.Samples) } }).Pack[1].Fir^Old", "FirOld", "First")]
    [InlineData("$survey = Get-StationSurvey | MAP\n($survey | % { [pscustomobject]@{ Details = $_.Stats } }).Details.Sig^Old", "SigOld", "'Signal Strength'")]
    [InlineData("(Get-StationSurvey | % { [pscustomobject]@{ Name = $_.Name; Stats = $_.Link } } | Group-Object Name)[0].Group[0].Stats.Sig^Old", "SigOld", "'Signal Strength'")]
    [InlineData("Get-StationSurvey | MAP | Where-Object { $_.Stats.Sig^Old -gt -90 }", "SigOld", "'Signal Strength'")]
    [InlineData("Get-StationSurvey | MAP | ? { ($PSItem.Stats.Sig^Old -gt -90) -and -not ($_.Samples[0].Unit -eq 'mV') }", "SigOld", "'Signal Strength'")]
    [InlineData("Get-StationSurvey | MAP | Where-Object -FilterScript:{ (-90 -lt $_.Stats.Sig^Old) -or ($_.Samples[1].Reading -ge 40) }", "SigOld", "'Signal Strength'")]
    [InlineData("Get-StationSurvey | MAP | Sort-Object -Descending -Stable -Property { $_.Samples[0].Rea^Old }, { $_.Stats.Band }", "ReaOld", "Reading")]
    [InlineData("(Get-StationSurvey | MAP | ? { ($_.Stats.Band -eq 'VHF') -and ($_.Samples[0].Reading -gt 10) } | sort-object -Property { $_.Samples[1].Reading }, { $_.Stats.Band } -Descending).Stats.Sig^Old", "SigOld", "'Signal Strength'")]
    public async Task RecordMapsCarryVerifiedNestedFieldsAcrossPipelineUses(string draft, string replaced, string insertion)
    {
        var (source, caret) = Unmark(Producer + draft.Replace("MAP", Map, StringComparison.Ordinal));
        await using var session = new PowerShellSession("mapped-record");
        foreach (var rows in new[] { await session.CompleteEditorAsync(source, caret, Token), await session.CompleteAsync(source, caret, Token) })
        {
            var row = Assert.Single(rows, item => IsMapped(item) && item.CompletionText == insertion);
            Assert.Equal(replaced, source.Substring(row.ReplacementIndex, row.ReplacementLength));
            Assert.True(await row.SourceDiskWitness!.IsCurrentAsync(Token));
        }
    }

    [Theory]
    [InlineData("Get-StationSurvey | ForEach-Object { [pscustomobject]@{ Survey = [pscustomobject]@{ Signal = $_.Link.Sig^Old } } }")]
    [InlineData("Get-StationSurvey | % -Process { [pscustomobject]@{ Survey = [ordered]@{ Signal = $PSItem.Link.Sig^Old } } }")]
    [InlineData("Get-StationSurvey | % { [pscustomobject]@{ Survey = @{ Raw = @{ Signal = $_.Link.Sig^Old } } } }")]
    [InlineData("Get-StationSurvey | % { [pscustomobject]@{ Info = [pscustomobject]@{ Name = 'Survey' }; Survey = @{ Signal = $_.Link.Sig^Old } } }")]
    public async Task InputFieldsRemainAvailableInsideNestedMapInitializers(string draft)
    {
        var (source, caret) = Unmark(Producer + draft);
        await using var session = new PowerShellSession("mapped-input");
        var suggestion = Assert.Single(await session.CompleteEditorAsync(source, caret, Token), IsSource);
        Assert.Equal("'Signal Strength'", suggestion.CompletionText);
        Assert.Equal("SigOld", source.Substring(suggestion.ReplacementIndex, suggestion.ReplacementLength));
    }

    [Theory]
    [InlineData("(LITERAL | % { [pscustomobject]@{ Stats = $_.Link } })[1].Stats.Sig^Old", true)]
    [InlineData("LITERAL | % { [pscustomobject]@{ Survey = @{ Signal = $_.Link.Sig^Old } } }", false)]
    [InlineData("LITERAL | Select-Object Link | % { [pscustomobject]@{ Stats = $_.Link } } | % { $_.Stats.Sig^Old }", true)]
    public async Task InlineLiteralRecordsDoNotRequireAProducerFunction(string draft, bool mapped)
    {
        var (source, caret) = Unmark(draft.Replace("LITERAL", Literal, StringComparison.Ordinal));
        await using var session = new PowerShellSession("mapped-literal");
        Predicate<CompletionItem> predicate = mapped ? IsMapped : IsSource;
        foreach (var rows in new[] { await session.CompleteEditorAsync(source, caret, Token), await session.CompleteAsync(source, caret, Token) })
        {
            var row = Assert.Single(rows, predicate);
            Assert.Contains("literal PowerShell records", row.ToolTip);
            Assert.Equal("'Signal Strength'", row.CompletionText);
            Assert.True(await row.SourceDiskWitness!.IsCurrentAsync(Token));
        }
    }

    [Theory]
    [InlineData("$( Write-Output 1 ); ")]
    [InlineData("$unknown; ")]
    public async Task OpaqueItemsPreventGuessingTheInlineRecordShape(string prefix)
    {
        var (source, caret) = Unmark("(@(" + prefix + "[pscustomobject]@{ Link = @{ Signal = 42 } }) | % { [pscustomobject]@{ Stats = $_.Link } })[0].Stats.Sig^Old");
        await using var session = new PowerShellSession("mapped-unproved-literal");
        Assert.DoesNotContain(await session.CompleteEditorAsync(source, caret, Token), IsMapped);
    }

    [Theory]
    [InlineData("(Get-StationSurvey | % -Parallel { [pscustomobject]@{ Stats = $_.Link } }).Stats.Sig^Old")]
    [InlineData("(Get-StationSurvey | % { [pscustomobject]@{ Stats = $_.Link } } { [pscustomobject]@{ Stats = $_.Link } }).Stats.Sig^Old")]
    [InlineData("(Get-StationSurvey | % { [pscustomobject]@{ Side = $( $_ = 'other' ); Stats = $_.Link } }).Stats.Sig^Old")]
    [InlineData("(Get-StationSurvey | % { $_.Link; [pscustomobject]@{ Stats = $_.Link } }).Stats.Sig^Old")]
    [InlineData("(Get-StationSurvey | % { [pscustomobject]@{ Stats = $_.ProcessUnknown() } }).Stats.Sig^Old")]
    [InlineData("(Get-StationSurvey | % { [pscustomobject]@{ Stats = $global:_.Link } }).Stats.Sig^Old")]
    [InlineData("(Get-StationSurvey | % { [pscustomobject]@{ Stats = $_.Link } })[1].Stats.Sig^Old")]
    [InlineData("function ForEach-Object {}; (Get-StationSurvey | MAP).Stats.Sig^Old")]
    [InlineData("(Get-StationSurvey | Select-Object Name | MAP).Stats.Sig^Old")]
    [InlineData("Get-StationSurvey | MAP | ? { $( $_ = 0; $true ) -and $_.Stats.Sig^Old }")]
    [InlineData("Get-StationSurvey | MAP | ? { $_.Stats.Sig^Old -and $_.Reset() }")]
    [InlineData("Get-StationSurvey | MAP | Sort-Object -Property { $_.Samples[0].Rea^Old }, { $_.Reset() }")]
    [InlineData("Get-StationSurvey | MAP | Sort-Object -InputObject @{} -Property { $_.Samples[0].Rea^Old }")]
    [InlineData("Get-StationSurvey | MAP | Sort-Object -Descending -Property { $global:_.Stats.Sig^Old }")]
    [InlineData("(Get-StationSurvey | MAP | ? { $_.Reset(); $true }).Stats.Sig^Old")]
    [InlineData("function Sort-Object {}; (Get-StationSurvey | MAP | Sort-Object { $_.Stats.Band }).Stats.Sig^Old")]
    public async Task AmbiguousMapsDoNotContributeNestedFields(string draft)
    {
        var (source, caret) = Unmark(Producer + draft.Replace("MAP", Map, StringComparison.Ordinal));
        await using var session = new PowerShellSession("mapped-ambiguous");
        Assert.DoesNotContain(await session.CompleteEditorAsync(source, caret, Token), IsMapped);
        Assert.DoesNotContain(await session.CompleteAsync(source, caret, Token), IsMapped);
    }

    [Theory]
    [InlineData("First = $( $_ = 0 )")]
    [InlineData("$( $_ = 0; 'First' ) = 1")]
    public async Task APrecedingNestedInitializerCannotRebindThePipelineItem(string entry)
    {
        var (source, caret) = Unmark(Producer + """
            Get-StationSurvey | ForEach-Object {
                [pscustomobject]@{ Survey = @{ First = $( $_ = 0 ); Signal = $_.Link.Sig^Old } }
            }
            """.Replace("First = $( $_ = 0 )", entry, StringComparison.Ordinal));
        await using var session = new PowerShellSession("mapped-opaque-prefix");
        Assert.DoesNotContain(await session.CompleteEditorAsync(source, caret, Token), IsSource);
    }

    [Fact]
    public async Task NativePowerShellKeepsAnOriginalStoredObjectAndTheNestedArray()
    {
        const string marker = "(Get-StationSurvey | % { [pscustomobject]@{ Stats = $_.Link } }).Stats.Sig^Old";
        var setup = Producer + """
            $survey = Get-StationSurvey
            $mapped = $survey | ForEach-Object {
                [pscustomobject]@{ Stats = $_.Link; Items = @([pscustomobject]@{ Reading = 12 }; $_.Samples) }
            }
            """;
        var (completion, offset) = Unmark(Producer + marker);
        await using var session = new PowerShellSession("mapped-native");
        var row = Assert.Single(await session.CompleteEditorAsync(completion, offset, Token), IsMapped);
        var accepted = Unmark(marker).Source.Replace("SigOld", row.CompletionText, StringComparison.Ordinal);
        var output = await ExecuteAsync(session, setup + "\n" + accepted + "\n[object]::ReferenceEquals($survey.Link, $mapped.Stats)\n$mapped.Items[1].Reading");
        Assert.Equal([-38, true, 31], output.Select(value => PSObject.AsPSObject(value!).BaseObject));
    }

    [Fact]
    public async Task RetargetingTheAliasInvalidatesAQueuedMapSuggestion()
    {
        var (source, caret) = Unmark(Producer + "(Get-StationSurvey | psa-map { [pscustomobject]@{ Stats = $_.Link } }).Stats.Sig^Old");
        await using var session = new PowerShellSession("mapped-witness");
        await ExecuteAsync(session, "Set-Alias psa-map ForEach-Object");
        var row = Assert.Single(await session.CompleteEditorAsync(source, caret, Token), IsMapped);
        Assert.True(await row.SourceDiskWitness!.IsCurrentAsync(Token));
        await ExecuteAsync(session, "Set-Alias psa-map Out-String");
        Assert.False(await row.SourceDiskWitness.IsCurrentAsync(Token));
        Assert.DoesNotContain(await session.CompleteEditorAsync(source, caret, Token), IsMapped);
    }

    [Fact]
    public async Task RetargetingAFilterInvalidatesAQueuedDownstreamRecordSuggestion()
    {
        var (source, caret) = Unmark(Producer + $"(Get-StationSurvey | {Map} | psa-filter {{ ($_.Stats.Band -eq 'VHF') -and ($_.Samples[0].Reading -ge 10) }}).Stats.Sig^Old");
        await using var session = new PowerShellSession("predicate-witness");
        await ExecuteAsync(session, "Set-Alias psa-filter Where-Object");
        var row = Assert.Single(await session.CompleteEditorAsync(source, caret, Token), IsMapped);
        Assert.True(await row.SourceDiskWitness!.IsCurrentAsync(Token));
        await ExecuteAsync(session, "Set-Alias psa-filter Out-String");
        Assert.False(await row.SourceDiskWitness.IsCurrentAsync(Token));
        Assert.DoesNotContain(await session.CompleteEditorAsync(source, caret, Token), IsMapped);
    }

    [Fact]
    public async Task FileBoundMapSuggestionsKeepTheInputHeaderWitness()
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        var csv = Path.Combine(files.Root, "stations.csv");
        await File.WriteAllTextAsync(csv, "Name,Signal\nBeacon,-38\n", Token);
        var request = files.Request("""
            $rows = Import-Csv -LiteralPath "$PSScriptRoot/stations.csv" | ForEach-Object {
                [pscustomobject]@{ Radio = @{ Strength = $_.Signal } }
            }
            $rows[0].Radio.Str^ength
            """);
        await using var session = new PowerShellSession("mapped-csv");
        var row = Assert.Single(await session.CompleteEditorAsync(request, Token), IsMapped);
        Assert.True(await row.SourceDiskWitness!.IsCurrentAsync(Token));
        await File.WriteAllTextAsync(csv, "Name,Quality\nBeacon,83\n", Token);
        Assert.False(await row.SourceDiskWitness.IsCurrentAsync(Token));
        Assert.DoesNotContain(await session.CompleteEditorAsync(request, Token), IsMapped);
    }

    internal static bool IsMapped(CompletionItem row) => row.ToolTip.StartsWith("Mapped record output:", StringComparison.Ordinal);
    private static bool IsSource(CompletionItem row) => row.ToolTip.StartsWith("Source record output:", StringComparison.Ordinal);

    private static (string Source, int Caret) Unmark(string marked)
    {
        var caret = marked.IndexOf('^');
        return (marked.Remove(caret, 1), caret);
    }

    private static async Task<IReadOnlyList<object?>> ExecuteAsync(PowerShellSession session, string text)
    {
        var events = await session.ExecuteAsync(new ExecutionRequest(text), Token);
        await foreach (var evt in events.ReadAllAsync(Token))
        {
            Assert.True(evt is not ErrorReceivedEvent, evt is ErrorReceivedEvent error ? error.Text : null);
            if (evt is ExecutionCompletedEvent completed) return completed.Summary.OutputObjects;
        }
        throw new InvalidOperationException("PowerShell did not complete.");
    }
}
