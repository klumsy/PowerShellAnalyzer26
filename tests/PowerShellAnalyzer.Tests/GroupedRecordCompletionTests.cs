using System.Management.Automation;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class GroupedRecordCompletionTests
{
    internal const string Producer = """
        function Get-SurveyRelay {
            [pscustomobject]@{
                Zone = 'Coastal'; 'Relay Station' = 'Beacon'; Link = @{ SignalDb = -38 }
            }
            [pscustomobject]@{
                Zone = 'Coastal'; 'Relay Station' = 'Alder'; Link = @{ SignalDb = -42 }
            }
            [pscustomobject]@{
                Zone = 'Harbor'; 'Relay Station' = 'Pier'; Link = @{ SignalDb = -53 }
            }
        }

        """;

    [Theory]
    [InlineData("$groups = Get-SurveyRelay | Group-Object -Property Zone\n$groups[0].Group[0].Rel^Old", "RelOld", "'Relay Station'")]
    [InlineData("(Get-SurveyRelay | Group-Object Zone)[0].Group[0].Link.Sig^Old", "SigOld", "SignalDb")]
    [InlineData("(Get-SurveyRelay | Group-Object Zone)[0].Group[0].^", "", "'Relay Station'")]
    [InlineData("Get-SurveyRelay | Group-Object -Property Zone | Sort-Object -Property Cou^Old", "CouOld", "Count")]
    [InlineData("Get-SurveyRelay | Group-Object -Property Zone | ForEach-Object { $_.Group[0].Rel^Old }", "RelOld", "'Relay Station'")]
    [InlineData("Get-SurveyRelay | Group-Object Zone | Select-Object -ExpandProperty Group | Select-Object Rel^Old", "RelOld", "'Relay Station'")]
    [InlineData("Get-SurveyRelay | Group-Object Zone | Select-Object -First 1 | Select-Object -ExpandProperty:Group | Select-Object Rel^Old", "RelOld", "'Relay Station'")]
    [InlineData("foreach ($row in Get-SurveyRelay | Group-Object Zone) { $row.Group[0].Rel^Old }", "RelOld", "'Relay Station'")]
    [InlineData("$groups = Get-SurveyRelay | Group-Object Zone\n($groups | Select-Object -ExpandProperty Group)[0].Rel^Old", "RelOld", "'Relay Station'")]
    [InlineData("$groups = Get-SurveyRelay | Group-Object Zone\nforeach ($row in $groups | Select-Object -ExpandProperty Group) { $row.Rel^Old }", "RelOld", "'Relay Station'")]
    [InlineData("Get-SurveyRelay | Group-Object -Property Zone,'Relay Station' -NoElement | Select-Object Cou^Old", "CouOld", "Count")]
    public async Task GroupsKeepTheInputFieldsInTheEditorAndRepl(string line, string replaced, string insertion)
    {
        var (source, caret) = Unmark(Producer + line);
        var token = TestContext.Current.CancellationToken;
        await using var session = new PowerShellSession("grouped-record");
        foreach (var rows in new[] { await session.CompleteEditorAsync(source, caret, token), await session.CompleteAsync(source, caret, token) })
        {
            var row = Assert.Single(rows, item => IsGroup(item) && item.CompletionText == insertion);
            Assert.Equal(replaced, source.Substring(row.ReplacementIndex, row.ReplacementLength));
            Assert.True(await row.SourceDiskWitness!.IsCurrentAsync(token));
        }
    }

    [Theory]
    [InlineData("(Get-SurveyRelay | Group-Object Zone -NoElement)[0].Group[0].Rel^Old")]
    [InlineData("(Get-SurveyRelay | Group-Object Zone -AsHashTable)[0].Group[0].Rel^Old")]
    [InlineData("(Get-SurveyRelay | Group-Object -InputObject @{} -Property Zone)[0].Group[0].Rel^Old")]
    [InlineData("(Get-SurveyRelay | Group-Object { 'Zone' })[0].Group[0].Rel^Old")]
    [InlineData("(Get-SurveyRelay | Group-Object Missing)[0].Group[0].Rel^Old")]
    [InlineData("(Get-SurveyRelay | Group-Object Zone).Group[0].Rel^Old")]
    [InlineData("(Get-SurveyRelay | Group-Object Zone)[0].Group[9].Rel^Old")]
    [InlineData("(Get-SurveyRelay | Group-Object Zone)[9].Cou^Old")]
    [InlineData("$groups = Get-SurveyRelay | Group-Object Zone\n$groups = 'different value'\n($groups | Select-Object -ExpandProperty Group)[0].Rel^Old")]
    [InlineData("Get-SurveyRelay | Group-Object Zone | Select-Object -ExpandProperty Name | Select-Object Rel^Old")]
    [InlineData("Get-SurveyRelay | Group-Object Zone | Select-Object -ExpandProperty Group -InputObject 'fake' | Select-Object Rel^Old")]
    [InlineData("function Group-Object {}; (Get-SurveyRelay | Group-Object Zone)[0].Group[0].Rel^Old")]
    public async Task AmbiguousGroupsDoNotSupplyInferredFields(string line)
    {
        var (source, caret) = Unmark(Producer + line);
        var token = TestContext.Current.CancellationToken;
        await using var session = new PowerShellSession("grouped-ambiguous");
        Assert.DoesNotContain(await session.CompleteEditorAsync(source, caret, token), IsGroup);
        Assert.DoesNotContain(await session.CompleteAsync(source, caret, token), IsGroup);
    }

    [Theory]
    [InlineData("function Group-Object { throw 'must not run' }")]
    [InlineData("$PSDefaultParameterValues['Group-Object:NoElement'] = $true")]
    [InlineData("$groups = 'a live receiver'")]
    public async Task CapturedGroupRowsRetireWhenTheirPowerShellBindingChanges(string change)
    {
        var (source, caret) = Unmark(Producer + "$groups = Get-SurveyRelay | Group-Object Zone\n$groups[0].Group[0].Rel^Old");
        var token = TestContext.Current.CancellationToken;
        await using var session = new PowerShellSession("grouped-live");
        var row = Assert.Single(await session.CompleteEditorAsync(source, caret, token), IsGroup);
        Assert.True(await row.SourceDiskWitness!.IsCurrentAsync(token));
        await ExecuteAsync(session, change);
        Assert.False(await row.SourceDiskWitness.IsCurrentAsync(token));
        Assert.DoesNotContain(await session.CompleteEditorAsync(source, caret, token), IsGroup);
    }

    [Fact]
    public async Task FileBoundGroupRowsRetireWhenTheInputSchemaChanges()
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        var token = TestContext.Current.CancellationToken;
        var csv = Path.Combine(files.Root, "relays.csv");
        await File.WriteAllTextAsync(csv, "Zone,Relay Station\nHarbor,Pier\n", token);
        var request = files.Request("""
            $groups = Import-Csv -LiteralPath "$PSScriptRoot/relays.csv" | Group-Object Zone
            ($groups | Select-Object -ExpandProperty Group)[0].Rel^Old
            """);
        await using var session = new PowerShellSession("grouped-csv");
        var row = Assert.Single(await session.CompleteEditorAsync(request, token), IsGroup);
        Assert.Equal("'Relay Station'", row.CompletionText);
        Assert.True(await row.SourceDiskWitness!.IsCurrentAsync(token));
        await File.WriteAllTextAsync(csv, "Zone,Relay Code\nHarbor,PIER\n", token);
        Assert.False(await row.SourceDiskWitness.IsCurrentAsync(token));
        Assert.Equal("'Relay Code'", Assert.Single(await session.CompleteEditorAsync(request, token), IsGroup).CompletionText);
    }

    [Fact]
    public async Task ASourceOnlyModuleSuppliesTheGroupedMemberBeforeImport()
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        var token = TestContext.Current.CancellationToken;
        await File.WriteAllTextAsync(files.ModulePath, Producer + "Export-ModuleMember -Function Get-SurveyRelay", token);
        var request = files.Request("""
            Import-Module "$PSScriptRoot/Route.psm1"
            (Get-SurveyRelay | Group-Object Zone)[0].Group[0].Link.Sig^Old
            """);
        await using var session = new PowerShellSession("grouped-module");
        var row = Assert.Single(await session.CompleteEditorAsync(request, token), IsGroup);
        Assert.Equal("SignalDb", row.CompletionText);
        Assert.True(await row.SourceDiskWitness!.IsCurrentAsync(token));
        Assert.Empty(await ExecuteAsync(session, "Get-Module -Name Route"));
        await File.AppendAllTextAsync(files.ModulePath, "\n# Later revision", token);
        Assert.False(await row.SourceDiskWitness.IsCurrentAsync(token));
    }

    [Fact]
    public async Task ExpandedGroupInsertionReadsAnOriginalRecordInNativePowerShell()
    {
        const string marker = """
            $groups = Get-SurveyRelay | Group-Object -Property Zone
            $groups[0].Group[0].Link.Sig^Old
            $groups | Select-Object -ExpandProperty Group | Select-Object -ExpandProperty 'Relay Station'
            """;
        var (source, caret) = Unmark(Producer + marker);
        var token = TestContext.Current.CancellationToken;
        await using var session = new PowerShellSession("grouped-native");
        var row = Assert.Single(await session.CompleteEditorAsync(source, caret, token), IsGroup);
        Assert.Equal("SignalDb", row.CompletionText);
        var accepted = source.Remove(row.ReplacementIndex, row.ReplacementLength).Insert(row.ReplacementIndex, row.CompletionText);
        var result = await ExecuteAsync(session, accepted);
        Assert.Equal([-38, "Beacon", "Alder", "Pier"], result.Select(value => value is PSObject wrapped ? wrapped.BaseObject : value));
    }

    internal static bool IsGroup(CompletionItem item) => item.ToolTip.StartsWith("Grouped record output:", StringComparison.Ordinal);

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
