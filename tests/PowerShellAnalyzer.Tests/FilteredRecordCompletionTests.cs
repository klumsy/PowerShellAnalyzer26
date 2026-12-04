using System.Management.Automation;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class FilteredRecordCompletionTests
{
    internal const string Source = """
        $readings = @(
            [pscustomobject]@{ Kind = 'Link'; Tier = 2; LinkOnly = 18; Packet = [pscustomobject]@{ 'Signal dB' = 55 } }
            [pscustomobject]@{ Kind = 'link'; Tier = 4; BackupOnly = 24; Packet = [pscustomobject]@{ 'Signal dB' = 62 } }
            [pscustomobject]@{ Kind = 'Battery'; Tier = 3; VoltageOnly = 48; Packet = [pscustomobject]@{ Voltage = 48 } }
        )

        """;

    [Theory]
    [InlineData("($readings | Where-Object Kind -ceq 'Link').Lin^Old", "LinkOnly", 18)]
    [InlineData("($readings | Where-Object -Value 'LINK' -Property Kind -eq | Select-Object -Last 1).Bac^Old", "BackupOnly", 24)]
    [InlineData("($readings | Where-Object -Property:Tier -ge -Value:4).Bac^Old", "BackupOnly", 24)]
    [InlineData("($readings | Where-Object { ($PSItem.Kind -eq 'LINK') -and ($_.Tier -le 2) }).Packet.Sig^Old", "'Signal dB'", 55)]
    [InlineData("($readings | where -FilterScript { -not ($_.Tier -lt 4) }).Bac^Old", "BackupOnly", 24)]
    [InlineData("($readings | Where-Object { $_.Tier -gt 4 -or $_.Kind -ceq 'Battery' }).Vol^Old", "VoltageOnly", 48)]
    [InlineData("$links = @($readings | Where-Object Kind -ne 'Battery'); $links[1].Packet.Sig^Old", "'Signal dB'", 62)]
    [InlineData("($readings | Where-Object { $_.Packet.Voltage -eq 48 }).Vol^Old", "VoltageOnly", 48, true)]
    public async Task KnownPredicatesUsePowerShellOrderingAndReturnTheActualField(string tail, string expected, int nativeValue,
        bool missingNestedField = false)
    {
        // For the last case every row must have a proven scalar at the path.
        var source = missingNestedField ? Source.Replace("'Signal dB' = 55", "'Signal dB' = 55; Voltage = 0", StringComparison.Ordinal)
            .Replace("'Signal dB' = 62", "'Signal dB' = 62; Voltage = 0", StringComparison.Ordinal) : Source;
        var (draft, caret) = Draft(tail, source);
        var token = TestContext.Current.CancellationToken;
        await using var session = new PowerShellSession("filtered-record-native");
        string? accepted = null;
        foreach (var items in new[] { await session.CompleteEditorAsync(draft, caret, token), await session.CompleteAsync(draft, caret, token) })
        {
            var item = Assert.Single(items, candidate => IsFiltered(candidate) && candidate.CompletionText == expected);
            Assert.Equal(caret + 3, item.ReplacementIndex + item.ReplacementLength);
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
    [InlineData("($readings | Where-Object Kind -ceq 'Not observed').Lin^Old")]
    [InlineData("($readings | Where-Object { $_.Packet.Voltage -eq 48 }).Vol^Old")]
    [InlineData("($readings | Where-Object { $_.Tier -eq '4' }).Bac^Old")]
    [InlineData("($readings | Where-Object { $_.Tier -gt 2147483648L }).Bac^Old")]
    [InlineData("($readings | Where-Object { throw 'not a passive filter' }).Lin^Old")]
    [InlineData("($readings | Where-Object -InputObject 'other' -Property Kind -eq 'Link').Lin^Old")]
    [InlineData("($readings | Where-Object -Property Kind -eq:$false 'Link').Lin^Old")]
    [InlineData("($readings | Where-Object -Property Kind -Value 'Link').Lin^Old")]
    [InlineData("($readings | Where-Object 'Ki*' -eq 'Link').Lin^Old")]
    [InlineData("function Where-Object { throw 'must not run' }; ($readings | Where-Object Kind -ceq 'Link').Lin^Old")]
    [InlineData("($readings | Where-Object Kind -ceq 'Link' | Where-Object { $_.Tier }).Lin^Old")]
    [InlineData("$picked = @($readings | Where-Object Kind -eq 'Link'); $picked[2].Lin^Old")]
    public async Task UnprovenFiltersDoNotOfferIndividualRowFields(string tail)
    {
        var (draft, caret) = Draft(tail);
        await using var session = new PowerShellSession("filtered-record-refusal");
        Assert.DoesNotContain(await session.CompleteEditorAsync(draft, caret, TestContext.Current.CancellationToken), IsFiltered);
        Assert.Null(session.NativeRunspace.SessionStateProxy.GetVariable("readings"));
    }

    [Fact]
    public async Task UnknownFilterStillOffersCommonFields()
    {
        var (draft, caret) = Draft("($readings | Where-Object { $_.Kind -like '*i*' }).Ki^Old");
        await using var session = new PowerShellSession("filtered-record-common");
        Assert.Contains(await session.CompleteEditorAsync(draft, caret, TestContext.Current.CancellationToken),
            item => item.SourceDiskWitness is not null && item.CompletionText == "Kind" && !IsFiltered(item));
    }

    [Fact]
    public async Task DownstreamPropertyArgumentsUseTheFilteredShape()
    {
        var (draft, caret) = Draft("$readings | Where-Object Kind -ceq 'Link' | Select-Object -Property Li^Old, Tier");
        var token = TestContext.Current.CancellationToken;
        await using var session = new PowerShellSession("filtered-record-property-consumer");
        var result = await session.CompleteEditorAsync(draft, caret, token);
        var item = Assert.Single(result, IsFiltered);
        Assert.Equal("LinkOnly", item.CompletionText);
        Assert.Equal("LiOld", draft.Substring(item.ReplacementIndex, item.ReplacementLength));
        Assert.True(await item.SourceDiskWitness!.IsCurrentAsync(token));
        Assert.Null(session.NativeRunspace.SessionStateProxy.GetVariable("readings"));
    }

    [Fact]
    public async Task NoMatchingRowsDoNotAdvertiseTheInputSchema()
    {
        var (draft, caret) = Draft("($readings | Where-Object Kind -ceq 'Absent').Ki^Old");
        await using var session = new PowerShellSession("filtered-record-empty");
        Assert.DoesNotContain(await session.CompleteEditorAsync(draft, caret, TestContext.Current.CancellationToken),
            item => item.SourceDiskWitness is not null && item.CompletionText == "Kind");
    }

    [Fact]
    public async Task SameLengthWorkspaceJsonEditChangesWhichRecordSurvivesTheFilter()
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        const string json = """[{"Site":1,"RelayNorth":15},{"Site":2,"RelaySouth":62}]""";
        var path = Path.Combine(files.Root, "survey.json");
        var token = TestContext.Current.CancellationToken;
        await File.WriteAllTextAsync(path, json, token);
        await using var session = new PowerShellSession("filtered-workspace-json", objectInspection: null, preloadBundledManagement: true);
        session.NativeRunspace.SessionStateProxy.Path.SetLocation(files.Root);
        var request = files.Request("(Get-Content -Raw ./survey.json | ConvertFrom-Json | Where-Object Site -eq 1L).Rel^Old");
        var first = Assert.Single(await session.CompleteEditorAsync(request, token), IsFiltered);
        Assert.Equal("RelayNorth", first.CompletionText);
        Assert.True(await first.SourceDiskWitness!.IsCurrentAsync(token));

        var timestamp = File.GetLastWriteTimeUtc(path);
        await File.WriteAllTextAsync(path, json.Replace("\"Site\":1", "\"Site\":3", StringComparison.Ordinal)
            .Replace("\"Site\":2", "\"Site\":1", StringComparison.Ordinal), token);
        File.SetLastWriteTimeUtc(path, timestamp);
        Assert.False(await first.SourceDiskWitness.IsCurrentAsync(token));
        var second = Assert.Single(await session.CompleteEditorAsync(request, token), IsFiltered);
        Assert.Equal("RelaySouth", second.CompletionText);
    }

    [Fact]
    public async Task RunspaceDefaultsRetireAnAlreadyOfferedFilteredField()
    {
        var (draft, caret) = Draft("($readings | Where-Object Kind -ceq 'Link').Lin^Old");
        var token = TestContext.Current.CancellationToken;
        await using var session = new PowerShellSession("filtered-record-defaults");
        var item = Assert.Single(await session.CompleteEditorAsync(draft, caret, token), IsFiltered);
        session.NativeRunspace.SessionStateProxy.SetVariable("PSDefaultParameterValues",
            new System.Collections.Hashtable { ["Where-Object:ErrorAction"] = "Stop" });
        Assert.False(await item.SourceDiskWitness!.IsCurrentAsync(token));
        Assert.DoesNotContain(await session.CompleteEditorAsync(draft, caret, token), IsFiltered);
    }

    internal static bool IsFiltered(CompletionItem item) => item.SourceDiskWitness is not null &&
        item.ToolTip.Contains("Filtered record output", StringComparison.Ordinal);

    private static (string Text, int Caret) Draft(string tail, string source = Source) =>
        (source + tail.Replace("^", "", StringComparison.Ordinal), source.Length + tail.IndexOf('^'));
}
