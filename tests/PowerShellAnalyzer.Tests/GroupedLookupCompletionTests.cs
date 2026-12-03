using System.Management.Automation;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class GroupedLookupCompletionTests
{
    internal const string Rows = """
        @(
            [pscustomobject]@{ Zone = 'North Bay'; Link = @{ Channel = 12 }; Relay = 'Beacon' }
            [pscustomobject]@{ Zone = 'North Bay'; Link = @{ Channel = 14; 'Signal Strength' = -42 }; Relay = 'Alder' }
            [pscustomobject]@{ Zone = 'Fisher''s Point'; Link = @{ Channel = 18 }; Relay = 'Pier' }
        )
        """;

    internal static readonly string Assignment = "$lookup = " + Rows + " | Group-Object -Property Zone -AsHashTable";

    [Theory]
    [InlineData("\n$lookup['Nor^Old'] # keep", "'NorOld'", "'North Bay'")]
    [InlineData("\n$lookup[\"Fis^Old\"] # keep", "\"FisOld\"", "'Fisher''s Point'")]
    [InlineData("\n$lookup[^] # keep", "", "'North Bay'")]
    [InlineData("\n${lookup}?[^] # keep", "", "'North Bay'")]
    [InlineData("\n$lookup['Nor^Old'][1].Link['Signal Strength']", "'NorOld'", "'North Bay'")]
    [InlineData("\n$lookup.'Nor^Old'[1]", "'NorOld'", "'North Bay'")]
    [InlineData("\n$lookup['North Bay'][1].Link.Sig^Old", "SigOld", "'Signal Strength'")]
    [InlineData("\n$lookup['North Bay'][1].Link['Ch^Old']", "'ChOld'", "'Channel'")]
    public async Task CompletesExactKeysAndIndexedRowsWithoutRunningInEitherSurface(string use, string replaced, string insertion)
    {
        var (source, caret) = Unmark(Assignment + use);
        var token = TestContext.Current.CancellationToken;
        await using var session = new PowerShellSession("group-lookup");
        foreach (var editor in new[] { true, false })
        {
            var items = editor ? await session.CompleteEditorAsync(source, caret, token) :
                await session.CompleteAsync(source, caret, token);
            var row = Assert.Single(items, item => IsLookup(item) && item.CompletionText == insertion);
            Assert.Equal(replaced, source.Substring(row.ReplacementIndex, row.ReplacementLength));
            Assert.True(await row.SourceDiskWitness!.IsCurrentAsync(token));
        }
        Assert.Empty(await ExecuteAsync(session, "Get-Variable lookup -ErrorAction SilentlyContinue"));
    }

    [Theory]
    [InlineData("-AsHashTable -AsString", "['Fisher''s Point'][0].Rel^Old", "Relay", "Pier")]
    [InlineData("-AHT", "['North Bay'][1].Link.Sig^Old", "'Signal Strength'", -42)]
    [InlineData("-AsHashTable -NoElement", "['Nor^Old'].Count", "'North Bay'", 0)]
    public async Task AcceptedInsertionReadsAnOriginalRowOrEmptyGroupInPowerShell(
        string flags, string use, string insertion, object expected)
    {
        var (source, caret) = Unmark("(" + Rows + " | Group-Object Zone " + flags + ")" + use);
        var token = TestContext.Current.CancellationToken;
        await using var session = new PowerShellSession("group-lookup-native");
        var row = Assert.Single(await session.CompleteEditorAsync(source, caret, token), item => IsLookup(item) &&
            item.CompletionText == insertion);
        var accepted = source.Remove(row.ReplacementIndex, row.ReplacementLength).Insert(row.ReplacementIndex, row.CompletionText);
        var value = Assert.Single(await ExecuteAsync(session, accepted));
        Assert.Equal(expected, value is PSObject wrapped ? wrapped.BaseObject : value);
    }

    [Theory]
    [InlineData("-AsHashTable", "$lookup['North Bay'][0].Link.Sig^Old")]
    [InlineData("-AsHashTable", "$lookup['Fisher''s Point'][1].Rel^Old")]
    [InlineData("-AsHashTable", "$lookup[0].Nor^Old")]
    [InlineData("-AsHashTable -NoElement", "$lookup['North Bay'][0].Rel^Old")]
    [InlineData("-AsHashTable -Property:Zone -Culture tr-TR", "$lookup['Nor^Old']")]
    [InlineData("-AsHashTable -AsString -Property Zone,Relay", "$lookup['Nor^Old']")]
    [InlineData("-AsHashTable -Property { $_.Zone }", "$lookup['Nor^Old']")]
    [InlineData("-AsHashTable | Sort-Object", "$lookup['Nor^Old']")]
    [InlineData("-AsHashTable", "$lookup = @{}\n$lookup['Nor^Old']")]
    public async Task DoesNotGuessMissingRowsOrAmbiguousGrouping(string flags, string use)
    {
        var groupProperty = flags.Contains("-Property", StringComparison.Ordinal) ? "" : " -Property Zone";
        var (source, caret) = Unmark($"$lookup = {Rows} | Group-Object{groupProperty} {flags}\n{use}");
        var token = TestContext.Current.CancellationToken;
        await using var session = new PowerShellSession("group-lookup-unproven");
        Assert.DoesNotContain(await session.CompleteEditorAsync(source, caret, token), IsLookup);
        Assert.DoesNotContain(await session.CompleteAsync(source, caret, token), IsLookup);
    }

    [Theory]
    [InlineData("Select-Object -First 1")]
    [InlineData("Where-Object Zone -EQ 'North Bay'")]
    [InlineData("Sort-Object Relay -Descending")]
    public async Task AStageThatCanChangeMembershipOrOrderDropsTheExactRows(string stage)
    {
        var (source, caret) = Unmark($"({Rows} | {stage} | Group-Object Zone -AsHashTable)['Fis^Old']");
        await using var session = new PowerShellSession("group-lookup-changed-order");
        Assert.DoesNotContain(await session.CompleteEditorAsync(source, caret, TestContext.Current.CancellationToken), IsLookup);
    }

    [Fact]
    public async Task CaseSensitiveGroupsKeepDistinctShapesAndCaseInsensitiveCollisionsAreNotGuessed()
    {
        const string rows = "@([pscustomobject]@{ Zone='Coast'; Name='Beacon' }, [pscustomobject]@{ Zone='coast'; Channel=14 })";
        var (source, caret) = Unmark($"({rows} | Group-Object Zone -AsHashTable -CaseSensitive)['coast'][0].Ch^Old");
        var token = TestContext.Current.CancellationToken;
        await using var session = new PowerShellSession("group-lookup-case");
        var row = Assert.Single(await session.CompleteEditorAsync(source, caret, token), IsLookup);
        Assert.Equal("Channel", row.CompletionText);
        var keys = Unmark($"({rows} | Group-Object Zone -AsHashTable -CaseSensitive)['coa^Old']");
        Assert.Equal(["'Coast'", "'coast'"], (await session.CompleteEditorAsync(keys.Source, keys.Caret, token))
            .Where(IsLookup).Select(item => item.CompletionText));
        var ambiguous = Unmark($"({rows} | Group-Object Zone -AsHashTable)['coa^Old']");
        Assert.DoesNotContain(await session.CompleteEditorAsync(ambiguous.Source, ambiguous.Caret, token), IsLookup);
    }

    [Fact]
    public async Task AWorkspaceFunctionSuppliesKeysBeforeImportAndItsSourceWitnessRetires()
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        var token = TestContext.Current.CancellationToken;
        const string function = "function Get-LookupSurvey { [pscustomobject]@{ Zone='North Bay'; Relay='Beacon' } }\n";
        await File.WriteAllTextAsync(files.ModulePath, function + "Export-ModuleMember -Function Get-LookupSurvey", token);
        var request = files.Request("""
            Import-Module "$PSScriptRoot/Route.psm1"
            $lookup = Get-LookupSurvey | Group-Object Zone -AsHashTable
            $lookup['Nor^Old']
            """);
        await using var session = new PowerShellSession("group-lookup-module");
        var row = Assert.Single(await session.CompleteEditorAsync(request, token), IsLookup);
        Assert.Equal("'North Bay'", row.CompletionText);
        Assert.Empty(await ExecuteAsync(session, "Get-Module -Name Route"));
        Assert.True(await row.SourceDiskWitness!.IsCurrentAsync(token));
        await File.WriteAllTextAsync(files.ModulePath, function.Replace("North Bay", "Northern Pier", StringComparison.Ordinal) +
            "Export-ModuleMember -Function Get-LookupSurvey", token);
        Assert.False(await row.SourceDiskWitness.IsCurrentAsync(token));
        Assert.Equal("'Northern Pier'", Assert.Single(await session.CompleteEditorAsync(request, token), IsLookup).CompletionText);
    }

    [Theory]
    [InlineData("function Group-Object { throw 'must not run' }")]
    [InlineData("$PSDefaultParameterValues['Group-Object:NoElement'] = $true")]
    [InlineData("$lookup = @{ unrelated = 1 }")]
    public async Task AChangedLiveBindingRetiresTheCapturedCandidate(string change)
    {
        var (source, caret) = Unmark(Assignment + "\n$lookup['North Bay'][1].Link.Sig^Old");
        var token = TestContext.Current.CancellationToken;
        await using var session = new PowerShellSession("group-lookup-binding");
        var row = Assert.Single(await session.CompleteEditorAsync(source, caret, token), IsLookup);
        Assert.True(await row.SourceDiskWitness!.IsCurrentAsync(token));
        await ExecuteAsync(session, change);
        Assert.False(await row.SourceDiskWitness.IsCurrentAsync(token));
        Assert.DoesNotContain(await session.CompleteEditorAsync(source, caret, token), IsLookup);
    }

    internal static bool IsLookup(CompletionItem item) => item.ToolTip.StartsWith("Grouped lookup output:", StringComparison.Ordinal);

    private static (string Source, int Caret) Unmark(string marked)
    {
        var caret = marked.IndexOf('^');
        return (marked.Remove(caret, 1), caret);
    }

    private static async Task<IReadOnlyList<object?>> ExecuteAsync(PowerShellSession session, string source)
    {
        var token = TestContext.Current.CancellationToken;
        var events = await session.ExecuteAsync(new ExecutionRequest(source), token);
        await foreach (var item in events.ReadAllAsync(token))
        {
            Assert.True(item is not ErrorReceivedEvent, item is ErrorReceivedEvent error ? error.Text : null);
            if (item is ExecutionCompletedEvent completed) return completed.Summary.OutputObjects;
        }
        throw new InvalidOperationException("PowerShell did not complete.");
    }
}
