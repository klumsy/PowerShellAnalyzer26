using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class DraftObjectMemberCompletionTests
{
    private const string Dictionary = """
        $inventory = [ordered]@{
            'Relay stations' = @{
                "O'Brien" = 17
                Spare = 22
            }
            Relay = [pscustomobject]@{ LatencyMs = 42 }
            Spares = @(@{ West = 1 }, @{ East = 2 })
        }

        """;

    private const string Definition = """
        $relay = [pscustomobject]@{
            Router = [pscustomobject][ordered]@{
                LatencyMs = 42
                'Last Reading' = 41
                "Link's Status" = 'Ready'
            }
            Routes = @(
                [pscustomobject]@{ PrimaryGateway = 'north' }
                [pscustomobject]@{ BackupGateway = 'west' }
            )
            Items = @([pscustomobject]@{ One = 1 }, [pscustomobject]@{ Two = 2 })
        }
        $threshold = 120

        """;

    [Theory]
    [InlineData("$relay.Router.Lat^Typo | Out-Null", "LatTypo", "LatencyMs", "LatencyMs")]
    [InlineData("$relay.Router.La^", "La", "Last Reading", "'Last Reading'")]
    [InlineData("$relay.Router.'Last^Typo'", "'LastTypo'", "Last Reading", "'Last Reading'")]
    [InlineData("$relay.Router?.^", "", "Link's Status", "'Link''s Status'")]
    [InlineData("$relay.Routes[1].Back^", "Back", "BackupGateway", "BackupGateway")]
    [InlineData("$relay.Items[1].Tw^", "Tw", "Two", "Two")]
    [InlineData("$result = (($relay.Router)).Lat^", "Lat", "LatencyMs", "LatencyMs")]
    public async Task CompletesTheExactNestedMemberOnBothIdleSurfaces(string query, string replaced, string name, string inserted)
    {
        await using var session = new PowerShellSession("draft record");
        var marked = Definition + query;
        var caret = marked.IndexOf('^');
        var text = marked.Remove(caret, 1);
        var token = TestContext.Current.CancellationToken;
        foreach (var rows in new[]
        {
            await session.CompleteEditorAsync(text, caret, token),
            await session.CompleteAsync(text, caret, token)
        })
        {
            var item = Assert.Single(rows, item => item.ListItemText == name);
            Assert.Equal(CompletionKind.Property, item.Kind);
            Assert.Contains("Source record field", item.ToolTip);
            Assert.Equal(inserted, item.CompletionText);
            Assert.Equal(replaced, text.Substring(item.ReplacementIndex, item.ReplacementLength));
            Assert.InRange(caret, item.ReplacementIndex, item.ReplacementIndex + item.ReplacementLength);
        }
    }

    [Fact]
    public async Task UsesTheOrdinaryFunctionBodyAndPreservesNativeRows()
    {
        await using var session = new PowerShellSession("local draft record");
        var token = TestContext.Current.CancellationToken;
        var source = "function Get-Relay {\n" + Definition + "$relay.Router.\n}";
        var caret = source.LastIndexOf('.') + 1;
        var rows = await session.CompleteEditorAsync(source, caret, token);
        Assert.Contains(rows, item => item.CompletionText == "'Last Reading'" && item.ToolTip.StartsWith("Source record field"));

        const string native = "([pscustomobject]@{ Items = @([pscustomobject]@{ One = 1 }, [pscustomobject]@{ Two = 2 }) }).Items[1].Tw";
        var candidate = Assert.Single(await session.CompleteAsync(native, native.Length, token), item => item.CompletionText == "Two");
        Assert.StartsWith("int Two", candidate.ToolTip);
    }

    [Theory]
    [InlineData("$inventory['Relay stations'][^] | Out-Null", "", "O'Brien", "'O''Brien'")]
    [InlineData("$inventory['Relay stations']['O^Typo'] # keep", "'OTypo'", "O'Brien", "'O''Brien'")]
    [InlineData("$inventory['Relay stations'][\"O^Typo\"] # keep", "\"OTypo\"", "O'Brien", "'O''Brien'")]
    [InlineData("$inventory['Relay stations']?[^]", "", "O'Brien", "'O''Brien'")]
    [InlineData("$inventory['Spares'][1][^]", "", "East", "'East'")]
    [InlineData("${inventory}?[^] | Out-Null", "", "Relay stations", "'Relay stations'")]
    [InlineData("$inventory['Relay'].Lat^Typo | Out-Null", "LatTypo", "LatencyMs", "LatencyMs")]
    [InlineData("$inventory.Relay.Lat^", "Lat", "LatencyMs", "LatencyMs")]
    public async Task CompletesNestedDictionaryKeysAndRecordFieldsBeforeExecutionOnBothSurfaces(
        string query, string replaced, string name, string inserted)
    {
        var marked = Dictionary + query;
        var caret = marked.IndexOf('^');
        var text = marked.Remove(caret, 1);
        await using var session = new PowerShellSession("draft dictionaries");
        var token = TestContext.Current.CancellationToken;
        foreach (var rows in new[]
        {
            await session.CompleteEditorAsync(text, caret, token),
            await session.CompleteAsync(text, caret, token)
        })
        {
            var item = Assert.Single(rows, item => item.ListItemText == name);
            Assert.Equal((CompletionKind.Property, inserted, replaced),
                (item.Kind, item.CompletionText, text.Substring(item.ReplacementIndex, item.ReplacementLength)));
            Assert.StartsWith("Source ", item.ToolTip);
        }
    }

    [Theory]
    [InlineData("$inventory[$unknown][^]")]
    [InlineData("$inventory['missing'][^]")]
    [InlineData("$inventory['Relay stations'] = @{}; $inventory['Relay stations'][^]")]
    [InlineData("Get-Something; $inventory['Relay stations'][^]")]
    [InlineData("& { $inventory['Relay stations'][^] }")]
    public async Task DraftOnlyIndexDoesNotGuessDynamicKeysOrPossiblyMutatedReceivers(string query)
    {
        var marked = Dictionary + query;
        var caret = marked.IndexOf('^');
        await using var session = new PowerShellSession("draft-only dictionary");
        Assert.Empty(await session.CompleteDraftIndexAsync(marked.Remove(caret, 1), caret, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task DraftOnlyIndexDoesNotRunValueExpressionsOrFallBackToAnExistingLiveReceiver()
    {
        const string marked = "$inventory = @{ Inner = @{ Candidate = $($global:psaDraftIndexRan = $true) } }; $inventory['Inner'][^]";
        var caret = marked.IndexOf('^');
        var text = marked.Remove(caret, 1);
        await using var session = new PowerShellSession("draft dictionary precedence");
        var token = TestContext.Current.CancellationToken;
        var key = Assert.Single(await session.CompleteDraftIndexAsync(text, caret, token));
        Assert.Equal("'Candidate'", key.CompletionText);
        var seeded = await session.ExecuteAsync(new ExecutionRequest(
            "$global:inventory = [pscustomobject]@{}; Add-Member -InputObject $inventory -MemberType ScriptProperty -Name Inner -Value { $global:psaDraftIndexRan = $true; @{ Hidden = 1 } }"), token);
        await foreach (var evt in seeded.ReadAllAsync(token))
            Assert.IsNotType<ErrorReceivedEvent>(evt);
        Assert.Empty(await session.CompleteDraftIndexAsync(text, caret, token));
        var witness = await session.ExecuteAsync(new ExecutionRequest("[bool]$global:psaDraftIndexRan"), token);
        await foreach (var evt in witness.ReadAllAsync(token))
            if (evt is ExecutionCompletedEvent completed)
                Assert.False(Assert.IsType<bool>(Assert.Single(completed.Summary.OutputObjects)));
    }

    [Fact]
    public async Task InlineShapeDoesNotEvaluateAFieldValueOrRegisterAnObject()
    {
        const string source = """
            ([pscustomobject]@{ Vital = [pscustomobject]@{
                PacketCount = $(Set-Variable -Name psaRecordProbe -Scope Global -Value 'must not run')
            } }).Vital.Pack
            """;
        await using var session = new PowerShellSession("inert records");
        var token = TestContext.Current.CancellationToken;
        Assert.Contains(await session.CompleteEditorAsync(source, source.Length, token),
            item => item.CompletionText == "PacketCount");
        var reader = await session.ExecuteAsync(new ExecutionRequest("Get-Variable psaRecordProbe -ErrorAction Ignore"), token);
        await foreach (var evt in reader.ReadAllAsync(token))
            if (evt is ExecutionCompletedEvent completed)
                Assert.Empty(completed.Summary.OutputObjects);
    }

    [Theory]
    [InlineData("$relay.Router = [pscustomobject]@{}; $relay.Router.Lat^")]
    [InlineData("if ($true) { $relay = $other }; $relay.Router.Lat^")]
    [InlineData("Invoke-Something; $relay.Router.Lat^")]
    [InlineData("& { $relay.Router.Lat^ }")]
    [InlineData("$relay.Routes[2].Back^")]
    [InlineData("$relay.Routes[$index].Back^")]
    [InlineData("$relay.Router.$name^")]
    public async Task MutationAmbiguousScopeAndDynamicOrUnprovedAccessDoNotProjectFields(string query)
    {
        await using var session = new PowerShellSession("record boundaries");
        var marked = Definition + query;
        var caret = marked.IndexOf('^');
        var rows = await session.CompleteEditorAsync(marked.Remove(caret, 1), caret, TestContext.Current.CancellationToken);
        Assert.DoesNotContain(rows, item => item.ToolTip.Contains("Source record field", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ExistingLiveVariablesKeepTheirNativeCompletion()
    {
        await using var session = new PowerShellSession("record precedence");
        var token = TestContext.Current.CancellationToken;
        var reader = await session.ExecuteAsync(new ExecutionRequest(
            "$relay = [pscustomobject]@{ Router = [pscustomobject]@{ Latitude = 18 } }"), token);
        await foreach (var evt in reader.ReadAllAsync(token))
            Assert.IsNotType<ErrorReceivedEvent>(evt);
        var text = Definition + "$relay.Router.Lat";
        var rows = await session.CompleteEditorAsync(text, text.Length, token);
        Assert.DoesNotContain(rows, row => row.ToolTip.Contains("Source record field", StringComparison.Ordinal));
        const string prompt = "$relay.Router.Lat";
        Assert.Contains(await session.CompleteAsync(prompt, prompt.Length, token), row => row.CompletionText == "Latitude");
    }
}
