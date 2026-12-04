using System.Management.Automation;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class RankedRecordCompletionTests
{
    internal const string Source = """
        $readings = @(
            [pscustomobject]@{ Rank = -18; Sequence = 20; Id = 1; NorthOnly = 11 }
            [pscustomobject]@{ Rank = 42; Sequence = 4; Id = 2; SouthOnly = 22; Payload = @{ 'Signal dB' = 53 } }
            [pscustomobject]@{ Rank = 42; Sequence = 12; Id = 3; EastOnly = 33 }
        )

        """;

    [Theory]
    [InlineData("($readings | Sort-Object -Property Rank,Sequence | Select-Object -First 1).Nor^Old", "NorthOnly", 11)]
    [InlineData("($readings | Sort-Object Rank,Sequence -Descending | Select-Object -First 1).Eas^Old", "EastOnly", 33)]
    [InlineData("($readings | Sort-Object -Descending -Stable 'Rank' | Select-Object -First 1).Sou^Old", "SouthOnly", 22)]
    [InlineData("($readings | Sort-Object -Property:Rank -Top:1 -Descending).Payload.Sig^Old", "'Signal dB'", 53)]
    [InlineData("($readings | Sort-Object Rank -Bottom 1).Eas^Old", "EastOnly", 33)]
    [InlineData("($readings | Sort-Object Rank -Bottom 1 -Descending).Nor^Old", "NorthOnly", 11)]
    [InlineData("($readings | Sort-Object Rank -Top 999 -Descending | Select-Object -First 1).Sou^Old", "SouthOnly", 22)]
    [InlineData("$ranked = @($readings | Sort-Object Rank,Sequence); $ranked[1].Sou^Old", "SouthOnly", 22)]
    [InlineData("$ranked = @($readings | Sort-Object Rank,Sequence -Top 2); $ranked[1].Payload.Sig^Old", "'Signal dB'", 53)]
    [InlineData("($readings | Select-Object Rank,Sequence,SouthOnly | Sort-Object Rank,Sequence | Select-Object -Index 1).Sou^Old", "SouthOnly", 22)]
    public async Task ExactFieldsOnBothSurfacesMatchTheEmbeddedEngine(string tail, string expected, int nativeValue)
    {
        var (draft, caret) = Draft(tail);
        var token = TestContext.Current.CancellationToken;
        await using var session = new PowerShellSession("ranked-record-native");
        string? accepted = null;
        foreach (var matches in new[] { await session.CompleteEditorAsync(draft, caret, token), await session.CompleteAsync(draft, caret, token) })
        {
            var item = Assert.Single(matches, row => IsRanked(row) && row.CompletionText == expected);
            Assert.Equal(caret + "Old".Length, item.ReplacementIndex + item.ReplacementLength);
            Assert.True(await item.SourceDiskWitness!.IsCurrentAsync(token));
            accepted = draft.Remove(item.ReplacementIndex, item.ReplacementLength).Insert(item.ReplacementIndex, item.CompletionText);
        }
        Assert.Null(session.NativeRunspace.SessionStateProxy.GetVariable("readings"));
        var result = await session.ExecuteAsync(new ExecutionRequest(accepted!), token);
        ExecutionSummary? summary = null;
        await foreach (var item in result.ReadAllAsync(token))
        {
            Assert.IsNotType<ErrorReceivedEvent>(item);
            if (item is ExecutionCompletedEvent completed) summary = completed.Summary;
        }
        Assert.NotNull(summary);
        var output = Assert.Single(summary.OutputObjects);
        Assert.Equal(nativeValue, Assert.IsType<int>(output is PSObject wrapped ? wrapped.BaseObject : output));
    }

    [Theory]
    [InlineData("($readings | Sort-Object Rank -Descending | Select-Object -First 1).Sou^Old")]
    [InlineData("($readings | Sort-Object { $_.Rank } -Top 1 -Descending).Sou^Old")]
    [InlineData("($readings | Sort-Object 'Ra*' -Top 1 -Descending).Sou^Old")]
    [InlineData("($readings | Sort-Object Rank -InputObject 'other' -Top 1).Sou^Old")]
    [InlineData("($readings | Sort-Object Rank -Stable -Top 1).Nor^Old")]
    [InlineData("($readings | Sort-Object Rank -Unique -Top 1 -Descending).Sou^Old")]
    [InlineData("($readings | Where-Object { $_.Rank } | Sort-Object Rank,Sequence -Top 1).Nor^Old")]
    [InlineData("($readings | Sort-Object Rank,Sequence -Top 1 -Descending | Where-Object { $_.Rank }).Eas^Old")]
    [InlineData("$ranked = @($readings | Sort-Object Rank,Sequence -Top 1); $ranked[1].Sou^Old")]
    [InlineData("function Sort-Object { throw 'must not run' }; ($readings | Sort-Object Rank -Top 1).Nor^Old")]
    [InlineData("$top = 1; ($readings | Sort-Object Rank -Top $top).Nor^Old")]
    [InlineData("(@([pscustomobject]@{ Rank = 0; NorOnly = 1 }; [pscustomobject]@{ Rank = 2147483648L; Other = 1 }) | Sort-Object Rank -Top 1).Nor^Old")]
    [InlineData("(@([pscustomobject]@{ Rank = 0; NorOnly = 1 }; [pscustomobject]@{ Priority = 7; Other = 1 }) | Sort-Object Rank -Top 1).Nor^Old")]
    [InlineData("(@([pscustomobject]@{ Rank = 0; NorOnly = 1 }; [pscustomobject]@{ Rank = 0.001; Other = 1 }) | Sort-Object Rank -Top 1).Nor^Old")]
    public async Task UnknownSortBindingsAndOrderDoNotNarrowToAnIndividualRow(string tail)
    {
        var (draft, caret) = Draft(tail);
        await using var session = new PowerShellSession("ranked-record-refusal");
        var token = TestContext.Current.CancellationToken;
        Assert.DoesNotContain(await session.CompleteEditorAsync(draft, caret, token), IsRanked);
        Assert.Null(session.NativeRunspace.SessionStateProxy.GetVariable("readings"));
    }

    [Fact]
    public async Task AnUnstableTieStillOffersFieldsSharedByAllPossibleRows()
    {
        var (draft, caret) = Draft("($readings | Sort-Object Rank -Descending | Select-Object -First 1).Ra^Old");
        await using var session = new PowerShellSession("ranked-record-common-fields");
        var token = TestContext.Current.CancellationToken;
        var item = Assert.Single(await session.CompleteEditorAsync(draft, caret, token), SelectedRowCompletionTests.IsSelected);
        Assert.Equal("Rank", item.CompletionText);
    }

    [Fact]
    public async Task RunspaceDefaultChangesRetireAnAlreadyOfferedRankedField()
    {
        var (draft, caret) = Draft("($readings | Sort-Object Rank,Sequence -Top 1).Nor^Old");
        await using var session = new PowerShellSession("ranked-record-defaults");
        var token = TestContext.Current.CancellationToken;
        var item = Assert.Single(await session.CompleteEditorAsync(draft, caret, token), IsRanked);
        session.NativeRunspace.SessionStateProxy.SetVariable("PSDefaultParameterValues",
            new System.Collections.Hashtable { ["Sort-Object:Descending"] = true });
        Assert.False(await item.SourceDiskWitness!.IsCurrentAsync(token));
        Assert.DoesNotContain(await session.CompleteEditorAsync(draft, caret, token), IsRanked);
    }

    [Fact]
    public async Task LiteralJsonSortComparesInt64KeysWithoutLosingPrecision()
    {
        const string json = "[{\"Rank\":9007199254740992,\"FirstOnly\":1},{\"Rank\":9007199254740993,\"NearestOnly\":2}]";
        var before = $"('{json}' | ConvertFrom-Json | Sort-Object Rank -Descending -Top 1).";
        var draft = before + "NeaOld";
        var token = TestContext.Current.CancellationToken;
        await using var session = new PowerShellSession("ranked-record-json");
        var item = Assert.Single(await session.CompleteAsync(draft, before.Length + 3, token), IsRanked);
        Assert.Equal("NearestOnly", item.CompletionText);
        Assert.Equal("NeaOld", draft.Substring(item.ReplacementIndex, item.ReplacementLength));
        var events = await session.ExecuteAsync(new ExecutionRequest(before + item.CompletionText), token);
        await foreach (var output in events.ReadAllAsync(token))
        {
            Assert.IsNotType<ErrorReceivedEvent>(output);
            if (output is ExecutionCompletedEvent completed)
            {
                var value = Assert.Single(completed.Summary.OutputObjects);
                Assert.Equal(2L, Assert.IsType<long>(value is PSObject wrapped ? wrapped.BaseObject : value));
                return;
            }
        }
        Assert.Fail("The JSON pipeline did not finish.");
    }

    [Fact]
    public async Task SameLengthWorkspaceJsonChangeRetiresTheChoiceAndRecomputesTheRank()
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        const string json = """[{"Rank":3,"RelayNorth":1},{"Rank":2,"RelaySouth":2}]""";
        var dataPath = Path.Combine(files.Root, "readings.json");
        var token = TestContext.Current.CancellationToken;
        await File.WriteAllTextAsync(dataPath, json, token);
        await using var session = new PowerShellSession("ranked-workspace-json", objectInspection: null, preloadBundledManagement: true);
        session.NativeRunspace.SessionStateProxy.Path.SetLocation(files.Root);
        var request = files.Request("(Get-Content -Raw ./readings.json | ConvertFrom-Json | Sort-Object Rank -Descending -Top 1).Rel^Old");
        var first = Assert.Single(await session.CompleteEditorAsync(request, token), IsRanked);
        Assert.Equal("RelayNorth", first.CompletionText);
        Assert.True(await first.SourceDiskWitness!.IsCurrentAsync(token));

        var timestamp = File.GetLastWriteTimeUtc(dataPath);
        await File.WriteAllTextAsync(dataPath, json.Replace("\"Rank\":3", "\"Rank\":1", StringComparison.Ordinal), token);
        File.SetLastWriteTimeUtc(dataPath, timestamp);
        Assert.False(await first.SourceDiskWitness.IsCurrentAsync(token));
        var next = Assert.Single(await session.CompleteEditorAsync(request, token), IsRanked);
        Assert.Equal("RelaySouth", next.CompletionText);
        Assert.Equal("# On disk", await File.ReadAllTextAsync(files.CallerPath, token));
    }

    internal static bool IsRanked(CompletionItem item) => item.SourceDiskWitness is not null &&
        item.ToolTip.Contains("Ranked record output", StringComparison.Ordinal);

    private static (string Text, int Caret) Draft(string tail) =>
        (Source + tail.Replace("^", "", StringComparison.Ordinal), Source.Length + tail.IndexOf('^'));
}
