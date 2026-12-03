using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class CalculatedPropertyCompletionTests
{
    internal const string Producer = """
        function Get-RelayReading {
            [pscustomobject]@{
                Station = 'Alder Wharf'
                Region = 'North Sound'
                Link = [pscustomobject]@{ 'Signal Strength' = -38; Band = 'VHF' }
            }
        }

        """;

    [Theory]
    [InlineData("Format-Table -AutoSize Station, @{Label='Signal'; Expression={$_.Link.Sig^Old}; Width=9}", "SigOld", "'Signal Strength'")]
    [InlineData("Format-Table -AutoSize -Property:Reg^Old", "RegOld", "Region")]
    [InlineData("Format-List -GroupBy @{N='Region'; E={$PSItem.Reg^Old}} -Property Station", "RegOld", "Region")]
    [InlineData("Format-List -Property @{ E = 'Sta^Old'; FormatString = '{0}' }", "'StaOld'", "'Station'")]
    [InlineData("Format-Wide -Column 2 -Property {$_.Sta^Old}", "StaOld", "Station")]
    [InlineData("Format-Custom -Depth 2 -Property @{Expression={$_.Reg^Old}; Depth=1}", "RegOld", "Region")]
    [InlineData("Microsoft.PowerShell.Utility\\ConvertTo-Html -Fragment -Property Station, @{ n='Area'; e={$_.Reg^Old} }", "RegOld", "Region")]
    [InlineData("Select-Object -First 1 Station, @{N='Band';E={$PSItem.Link.Ba^Old}}", "BaOld", "Band")]
    [InlineData("Group-Object -NoElement @{Expression={$_.Reg^Old}}", "RegOld", "Region")]
    [InlineData("Sort-Object -Stable -Property @{Expression={$_.Reg^Old};Descending=$true}", "RegOld", "Region")]
    [InlineData("Sort-Object -Property @{Expression={$_.Region};Descending=$true} | Format-Table @{N='Area'; E={$_.Reg^Old}}", "RegOld", "Region")]
    [InlineData("Measure-Object -Property {$_.Link.Sig^Old} -Average", "SigOld", "'Signal Strength'")]
    public async Task EditorAndReplCompleteExactSelectorsWithoutExecutingDraft(string consumer, string replaced, string insertion)
    {
        var (source, caret) = Unmark(Producer + "Get-RelayReading | " + consumer + " # keep suffix");
        var token = TestContext.Current.CancellationToken;
        await using var session = new PowerShellSession("calculated-property");
        foreach (var rows in new[] { await session.CompleteEditorAsync(source, caret, token), await session.CompleteAsync(source, caret, token) })
        {
            var row = Assert.Single(rows, candidate => IsSourceProperty(candidate) && candidate.CompletionText == insertion);
            Assert.Equal(replaced, source.Substring(row.ReplacementIndex, row.ReplacementLength));
            Assert.True(await row.SourceDiskWitness!.IsCurrentAsync(token));
        }
    }

    [Theory]
    [InlineData("Format-Table -Property @{ N='Reg^Old'; E={$_.Region} }")]
    [InlineData("Format-Table -Property @{ N='Region'; E={$_.Reg^Old}; Expression={$_.Station} }")]
    [InlineData("Format-Table -GroupBy @{ E={$_.Reg^Old}; Width=8 }")]
    [InlineData("Format-Table -View Unknown -Property @{ E={$_.Sta^Old} }")]
    [InlineData("Format-Table -InputObject @{} -Property @{ E={$_.Sta^Old} }")]
    [InlineData("Format-Table -Property @{ N=$(Get-Thing); E={$_.Sta^Old} }")]
    [InlineData("Format-Table -Property @{ E={$_.Station.ToUpper() + $_.Reg^Old} }")]
    [InlineData("Format-Table -Property @{ E={$_.Station = 'new'; $_.Reg^Old} }")]
    [InlineData("Format-Table -Property @{ E={$_.Reg^Old} }, { $_ = 'new' }")]
    [InlineData("Format-Table -Property @{ E={$_.Reg^Old} } @formatOptions")]
    [InlineData("Measure-Object -Sum -Property @{ E={$_.Link.Sig^Old} }")]
    [InlineData("Where-Object -Property @{ E={$_.Reg^Old} }")]
    [InlineData("Sort-Object -Property { $_.Reg^Old }, { $_.Reset() }")]
    [InlineData("Sort-Object -Property @{ E={$_.Region}; Name='Not valid' } | Format-Table @{ E={$_.Reg^Old} }")]
    public async Task DoesNotInferUnverifiedOptionValuesOrPipelineBindings(string consumer)
    {
        var (source, caret) = Unmark(Producer + "Get-RelayReading | " + consumer);
        var token = TestContext.Current.CancellationToken;
        await using var session = new PowerShellSession("invalid-selector");
        Assert.DoesNotContain(await session.CompleteEditorAsync(source, caret, token), IsSourceProperty);
        Assert.DoesNotContain(await session.CompleteAsync(source, caret, token), IsSourceProperty);
    }

    [Fact]
    public async Task AcceptedHtmlColumnRendersAndAliasRebindingRetiresTheSuggestion()
    {
        var (source, caret) = Unmark(Producer +
            "Get-RelayReading | RelayTable -Property Station, @{N='Signal dBm'; E={$_.Link.Sig^Old}} -Fragment");
        var token = TestContext.Current.CancellationToken;
        await using var session = new PowerShellSession("calculated-native");
        await ExecuteAsync(session, "Set-Alias RelayTable ConvertTo-Html");
        var row = Assert.Single(await session.CompleteEditorAsync(source, caret, token), IsSourceProperty);
        Assert.Equal("'Signal Strength'", row.CompletionText);
        Assert.True(await row.SourceDiskWitness!.IsCurrentAsync(token));
        var accepted = source.Remove(row.ReplacementIndex, row.ReplacementLength).Insert(row.ReplacementIndex, row.CompletionText);
        var html = string.Join("\n", await ExecuteAsync(session, accepted));
        Assert.Contains("<th>Signal dBm</th>", html);
        Assert.Contains("<td>-38</td>", html);
        await ExecuteAsync(session, "Set-Alias RelayTable Out-Null");
        Assert.False(await row.SourceDiskWitness.IsCurrentAsync(token));
        Assert.DoesNotContain(await session.CompleteEditorAsync(source, caret, token), IsSourceProperty);
    }

    [Theory]
    [InlineData("'{\"Zone\":\"North\"}' | ConvertFrom-Json -AsHashtable | Format-List -GroupBy ^", "", "Zone")]
    [InlineData("'{\"Zone\":\"North\"}' | ConvertFrom-Json -AsHashtable | Format-List -GroupBy {$_.^} Zone", "", "Zone")]
    [InlineData("'{\"Info\":{\"Channels\":[\"VHF\"]}}' | ConvertFrom-Json -AsHashtable | ConvertTo-Html -Fragment @{n='Channels'; e={$PSItem['Info']['Ch^Old'][0]}}", "'ChOld'", "'Channels'")]
    [InlineData("Get-Date | Select-Object @{n='Cycle Code'; e={'A42'}} | Format-List @{e={$_.Cyc^Old}}", "CycOld", "'Cycle Code'")]
    public async Task AlsoSupportsStoredDictionaryKeysAndProjectedNativeColumns(string draft, string replaced, string insertion)
    {
        var (source, caret) = Unmark(draft);
        var token = TestContext.Current.CancellationToken;
        await using var session = new PowerShellSession("additional-calc-inputs");
        foreach (var rows in new[] { await session.CompleteEditorAsync(source, caret, token), await session.CompleteAsync(source, caret, token) })
        {
            var row = Assert.Single(rows, row => row.SourceDiskWitness is not null && row.CompletionText == insertion);
            Assert.Equal(replaced, source.Substring(row.ReplacementIndex, row.ReplacementLength));
        }
    }

    [Fact]
    public async Task WorkspaceProducerIsNotImportedAndItsChangedFieldsRetireTheSuggestion()
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        var token = TestContext.Current.CancellationToken;
        await File.WriteAllTextAsync(files.ModulePath, Producer + "Export-ModuleMember -Function Get-RelayReading", token);
        var request = files.Request("""
            Import-Module "$PSScriptRoot/Route.psm1"
            Get-RelayReading | ConvertTo-Html -Fragment @{N='Signal';E={$_.Link.Sig^Old}}
            """);
        await using var session = new PowerShellSession("calculated-workspace-module");
        var row = Assert.Single(await session.CompleteEditorAsync(request, token), IsSourceProperty);
        Assert.Equal("'Signal Strength'", row.CompletionText);
        Assert.True(await row.SourceDiskWitness!.IsCurrentAsync(token));
        Assert.Empty(await ExecuteAsync(session, "Get-Module Route"));
        await File.WriteAllTextAsync(files.ModulePath, Producer.Replace("Signal Strength", "Noise", StringComparison.Ordinal) +
            "Export-ModuleMember -Function Get-RelayReading", token);
        Assert.False(await row.SourceDiskWitness.IsCurrentAsync(token));
        Assert.DoesNotContain(await session.CompleteEditorAsync(request, token), IsSourceProperty);
    }

    [Fact]
    public async Task DemoCompletesSignalColumnsWhenEachRegionIsAnUnrunDraft()
    {
        var token = TestContext.Current.CancellationToken;
        var source = await File.ReadAllTextAsync(Path.Combine(TestPaths.FindRepoRoot(), "scripts",
            "66zj-Calculated-Property-IntelliSense-Demo.ps1"), token);
        const string member = ".'Signal Strength'";
        var count = 0;
        await using var session = new PowerShellSession("calculated-demo");
        foreach (var region in source.Split("#region ", StringSplitOptions.None).Skip(1))
        {
            var draft = "#region " + region;
            for (var start = draft.IndexOf(member, StringComparison.Ordinal); start >= 0;
                 start = draft.IndexOf(member, start + member.Length, StringComparison.Ordinal))
            {
                const string prefixWithTypo = "SigOld";
                var edited = draft.Remove(start + 1, member.Length - 1).Insert(start + 1, prefixWithTypo);
                var rows = await session.CompleteEditorAsync(edited, start + 4, token);
                Assert.True(rows.Any(row => row.CompletionText == "'Signal Strength'" &&
                    row.ReplacementIndex == start + 1 && row.ReplacementLength == prefixWithTypo.Length),
                    $"Could not complete the field at {start} in {draft}");
                count++;
            }
        }
        Assert.Equal(4, count);
    }

    internal static bool IsSourceProperty(CompletionItem row) =>
        row.SourceDiskWitness is not null && row.ToolTip.Contains("record output:", StringComparison.Ordinal);

    private static (string Text, int Caret) Unmark(string marked)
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
