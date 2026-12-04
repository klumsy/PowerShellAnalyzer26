using System.Management.Automation;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class ForEachProjectionCompletionTests
{
    internal const string Json = """
        '[{"Packet":{"Relay Station":"Alder","SignalDb":-42}},{"Packet":{"Relay Station":"Pier","SignalDb":-53}}]' | ConvertFrom-Json
        """;

    [Theory]
    [InlineData(" | ForEach-Object Packet | Sort-Object -Property Rel^Old", "'Relay Station'")]
    [InlineData(" | % -MemberName:Packet | Where-Object { $_.Sig^Old -lt -45 }", "SignalDb")]
    [InlineData(" | % -MemberName:'Packet' | Where-Object { $_.Sig^Old -lt -45 }", "SignalDb")]
    [InlineData(" | ForEach-Object -Process { $PSItem.Packet } | Select-Object Rel^Old", "'Relay Station'")]
    [InlineData(" | ForEach-Object { $_.'Packet' } | Select-Object Rel^Old", "'Relay Station'")]
    [InlineData(" | ForEach-Object { $_.Packet } | Measure-Object -Property Sig^Old", "SignalDb")]
    [InlineData(" | ForEach-Object { $_.'Packet' } | Measure-Object -Property Sig^Old", "SignalDb")]
    public async Task StoredFieldsReachTheNextPipelineStageOnBothSurfaces(string tail, string insertion)
    {
        var (source, caret) = Unmark(Json + tail);
        var token = TestContext.Current.CancellationToken;
        await using var session = new PowerShellSession("expanded-records");
        foreach (var result in new[] { await session.CompleteEditorAsync(source, caret, token), await session.CompleteAsync(source, caret, token) })
        {
            var row = Assert.Single(result, item => IsExpanded(item) && item.CompletionText == insertion);
            Assert.True(await row.SourceDiskWitness!.IsCurrentAsync(token));
            Assert.EndsWith("Old", source.Substring(row.ReplacementIndex, row.ReplacementLength), StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("| ForEach-Object { $_['Packet'][1] } | Select-Object Rel^Old", "'Relay Station'")]
    [InlineData("| ForEach-Object -MemberName Packet | Sort-Object -Property Sig^Old", "SignalDb")]
    public async Task ReadsSavedDictionaryKeysAndEnumeratesOnlyTheEmittedArray(string tail, string insertion)
    {
        const string data = """
            '[{"Packet":[{"SignalDb":-42},{"Relay Station":"Alder","SignalDb":-43}]},{"Packet":[{"SignalDb":-53},{"Relay Station":"Pier","SignalDb":-54}]}]' | ConvertFrom-Json -AsHashtable
            """;
        var (source, caret) = Unmark(data + " " + tail);
        await using var session = new PowerShellSession("dictionary-lookup");
        var token = TestContext.Current.CancellationToken;
        Assert.Contains(await session.CompleteEditorAsync(source, caret, token), item => IsExpanded(item) && item.CompletionText == insertion);
    }

    [Fact]
    public async Task CarriesSavedRecordsIntoLaterForeachAndMatchesPowerShellOutput()
    {
        var (source, caret) = Unmark("$packets = " + Json + """
             | ForEach-Object { $_.Packet }
            foreach ($packet in $packets) { $packet.Rel^Old }
            """);
        await using var session = new PowerShellSession("expanded-native");
        var token = TestContext.Current.CancellationToken;
        var row = Assert.Single(await session.CompleteEditorAsync(source, caret, token), IsExpanded);
        var accepted = source.Remove(row.ReplacementIndex, row.ReplacementLength).Insert(row.ReplacementIndex, row.CompletionText);
        var output = await ExecuteAsync(session, accepted, token);
        Assert.Equal(["Alder", "Pier"], output.Select(item => item is PSObject wrapper ? wrapper.BaseObject : item));
    }

    [Fact]
    public async Task MaterializedProjectionUsesTheExactIndexRatherThanMergingUnrelatedFields()
    {
        const string array = """
            $rows = @('[{"Packet":[{"SignalDb":-42},{"Health":"Ready"}]},{"Packet":[{"Route":"Pier"}]}]' |
                ConvertFrom-Json | ForEach-Object Packet)
            """;
        var (source, caret) = Unmark(array + "\n$rows[1].Hea^Old");
        await using var session = new PowerShellSession("expanded-index");
        var token = TestContext.Current.CancellationToken;
        var row = Assert.Single(await session.CompleteEditorAsync(source, caret, token), IsExpanded);
        Assert.Equal("Health", row.CompletionText);
        var accepted = source.Remove(row.ReplacementIndex, row.ReplacementLength).Insert(row.ReplacementIndex, row.CompletionText);
        Assert.Equal("Ready", Assert.Single(await ExecuteAsync(session, accepted, token)));
        foreach (var access in new[] { "$rows[0].Hea^Old", "$rows[3].Hea^Old" })
        {
            var (wrong, wrongCaret) = Unmark(array + "\n" + access);
            Assert.DoesNotContain(await session.CompleteEditorAsync(wrong, wrongCaret, token), IsExpanded);
        }
    }

    [Fact]
    public async Task GroupRowsCanFlowThroughTheSamePassiveExpansion()
    {
        var (source, caret) = Unmark(GroupedRecordCompletionTests.Producer +
            "Get-SurveyRelay | Group-Object Zone | ForEach-Object { $_.Group } | Select-Object Rel^Old");
        await using var session = new PowerShellSession("expanded-group");
        var row = Assert.Single(await session.CompleteEditorAsync(source, caret, TestContext.Current.CancellationToken), IsExpanded);
        Assert.Equal("'Relay Station'", row.CompletionText);
    }

    [Fact]
    public async Task WorkspaceFileProjectionChecksTheSavedDocumentAgainAtAcceptance()
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        var json = Path.Combine(files.Root, "survey.json");
        var token = TestContext.Current.CancellationToken;
        await File.WriteAllTextAsync(json, """{"Packet":{"Relay Station":"Alder"}}""", token);
        var request = files.Request("""
            Get-Content -Raw -LiteralPath "$PSScriptRoot/survey.json" |
                ConvertFrom-Json | ForEach-Object { $_.Packet } | Select-Object Rel^Old
            """);
        await using var session = new PowerShellSession("expanded-workspace-file", objectInspection: null, preloadBundledManagement: true);
        var row = Assert.Single(await session.CompleteEditorAsync(request, token), IsExpanded);
        Assert.Equal("'Relay Station'", row.CompletionText);
        Assert.True(await row.SourceDiskWitness!.IsCurrentAsync(token));

        await File.WriteAllTextAsync(json, """{"Packet":{"Relay Name":"Pier"}}""", token);
        Assert.False(await row.SourceDiskWitness.IsCurrentAsync(token));
        Assert.Equal("'Relay Name'", Assert.Single(await session.CompleteEditorAsync(request, token), IsExpanded).CompletionText);
    }

    [Theory]
    [InlineData(" | ForEach-Object -MemberName P* | Select-Object Rel^Old")]
    [InlineData(" | ForEach-Object -MemberName Packet -ArgumentList 1 | Select-Object Rel^Old")]
    [InlineData(" | ForEach-Object -WhatIf -MemberName Packet | Select-Object Rel^Old")]
    [InlineData(" | ForEach-Object -Parallel { $_.Packet } -AsJob | Select-Object Rel^Old")]
    [InlineData(" | ForEach-Object { $_.Packet.ToString() } | Select-Object Rel^Old")]
    [InlineData(" | ForEach-Object { $_.Packet; throw 'must not run' } | Select-Object Rel^Old")]
    [InlineData(" | ForEach-Object { $_.$name } | Select-Object Rel^Old")]
    [InlineData(" | ForEach-Object { ,$_.Packet } | Select-Object Rel^Old")]
    [InlineData(" | ForEach-Object { $_.Missing } | Select-Object Rel^Old")]
    public async Task DoesNotInferMethodsCallbacksOrUncertainSelectors(string tail)
    {
        var (source, caret) = Unmark(Json + tail);
        await using var session = new PowerShellSession("expanded-refusal");
        Assert.DoesNotContain(await session.CompleteEditorAsync(source, caret, TestContext.Current.CancellationToken), IsExpanded);
    }

    [Theory]
    [InlineData(" | ForEach-Object { $_.'Packet' }\n[Example.Type, Example.Assembly]")]
    [InlineData(" | ForEach-Object { $_.'Packet[Example.Type, Example.Assembly]' }")]
    [InlineData(" | ForEach-Object -MemberName:\"$selected\"")]
    public void QuotedSelectorsDoNotHideAssemblySyntaxOrInterpolation(string tail)
    {
        Assert.False(SourceOutputCompletion.CanParseWithInertRecordLiteral(Json + tail));
    }

    [Theory]
    [InlineData("Set-Alias -Name '%' -Value Write-Output -Option AllScope -Force")]
    [InlineData("$PSDefaultParameterValues['ForEach-Object:WhatIf'] = $true")]
    [InlineData("$WhatIfPreference = $true")]
    [InlineData("$ConfirmPreference = 'Low'")]
    public async Task StaleCommandOrDefaultsRetireAProvenEdit(string change)
    {
        var (source, caret) = Unmark(Json + " | % Packet | Select-Object Sig^Old");
        await using var session = new PowerShellSession("expanded-stale");
        var token = TestContext.Current.CancellationToken;
        var row = Assert.Single(await session.CompleteEditorAsync(source, caret, token), IsExpanded);
        Assert.True(await row.SourceDiskWitness!.IsCurrentAsync(token));
        await ExecuteAsync(session, change, token);
        Assert.False(await row.SourceDiskWitness.IsCurrentAsync(token));
        Assert.DoesNotContain(await session.CompleteEditorAsync(source, caret, token), IsExpanded);
    }

    internal static bool IsExpanded(CompletionItem item) => item.ToolTip.StartsWith("Expanded record output:", StringComparison.Ordinal);

    private static (string Source, int Caret) Unmark(string marked)
    {
        var caret = marked.IndexOf('^');
        return (marked.Remove(caret, 1), caret);
    }

    internal static async Task<IReadOnlyList<object?>> ExecuteAsync(PowerShellSession session, string script, CancellationToken token)
    {
        var reader = await session.ExecuteAsync(new ExecutionRequest(script), token);
        IReadOnlyList<object?>? output = null;
        await foreach (var item in reader.ReadAllAsync(token))
        {
            Assert.False(item is ErrorReceivedEvent, (item as ErrorReceivedEvent)?.Text);
            if (item is ExecutionCompletedEvent completed) output = completed.Summary.OutputObjects;
        }
        return Assert.IsAssignableFrom<IReadOnlyList<object?>>(output);
    }
}
