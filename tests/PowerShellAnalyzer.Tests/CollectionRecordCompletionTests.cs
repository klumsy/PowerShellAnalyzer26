using System.Management.Automation;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class CollectionRecordCompletionTests
{
    internal const string Input = """
        $rows = @('[{"State":"Ready","Packet":{"Relay Station":"Alder","Signal":42}},{"State":"Hold","Packet":{"Relay Station":"Pier","Signal":53}}]' |
            ConvertFrom-Json)

        """;

    [Theory]
    [InlineData("$rows.Where({ $_.Sta^Old -eq 'Ready' })", "StaOld", "State")]
    [InlineData("$rows.PSWhere({ $PSItem.Packet.Sig^Old -gt 40 }, 'Split')", "SigOld", "Signal")]
    [InlineData("$rows.ForEach({ $_.Packet.Rel^Old })", "RelOld", "'Relay Station'")]
    [InlineData("$rows.Where({ $_.State -eq 'Ready' }, 'First')[0].Pa^Old", "PaOld", "Packet")]
    [InlineData("$rows.PSWhere({ $_.State -eq 'Ready' }).PSForEach({ $_.Packet })[0].Rel^Old", "RelOld", "'Relay Station'")]
    [InlineData("$packets = $rows.Where({ $_.State -eq 'Ready' }).ForEach({ $_.Packet })\n$packets[0].Rel^Old", "RelOld", "'Relay Station'")]
    [InlineData("$rows.Where{ $_.Sta^Old -eq 'Ready' }", "StaOld", "State")]
    public async Task VerifiedCollectionMethodsCarrySourceFieldsOnBothSurfaces(string tail, string replaced, string insertion)
    {
        var (source, caret) = Unmark(Input + tail);
        var token = TestContext.Current.CancellationToken;
        await using var session = new PowerShellSession("collection-record");
        foreach (var suggestions in new[] { await session.CompleteEditorAsync(source, caret, token), await session.CompleteAsync(source, caret, token) })
        {
            var item = Assert.Single(suggestions, row => IsCollection(row) && row.CompletionText == insertion);
            Assert.Equal(replaced, source.Substring(item.ReplacementIndex, item.ReplacementLength));
            Assert.True(await item.SourceDiskWitness!.IsCurrentAsync(token));
        }
    }

    [Theory]
    [InlineData("@([pscustomobject]@{ Signal=42 }, [pscustomobject]@{ Signal=53 }).Where({ $_.Sig^Old -gt 40 })", "Signal")]
    [InlineData("$nodes = @([pscustomobject]@{ State='Ready' }); $nodes.PSForEach({ $_.Sta^Old })", "State")]
    [InlineData("$nodes = @(@{ Signal=42 }); $nodes.Where({ $_.Sig^Old -gt 40 })", "Signal")]
    [InlineData("""'[{"Signal":42}]' | ConvertFrom-Json -OutVariable list | Out-Null; $list.PSWhere({ $_.Sig^Old -gt 40 })""", "Signal")]
    [InlineData("""@('[{"Packet":{"Signal":42}}]' | ConvertFrom-Json).Where({ $_.Packet.Sig^Old -gt 40 })""", "Signal")]
    public async Task LiteralArraysDirectPipelinesAndStoredListsCanSupplyTheCallback(string draft, string insertion)
    {
        var (source, caret) = Unmark(draft);
        await using var session = new PowerShellSession("collection-source-record");
        var token = TestContext.Current.CancellationToken;
        Assert.Contains(await session.CompleteEditorAsync(source, caret, token), row => IsCollection(row) && row.CompletionText == insertion);
    }

    [Theory]
    [InlineData("$rows.Where({ $_.State -eq 'Ready' }, 'Split')[0].Pa^Old")]
    [InlineData("$rows.Where({ $_.State -eq 'Ready' }, 'First', 1)[1].Pa^Old")]
    [InlineData("$rows.Where({ $_.State -eq 'Ready' }, $selection)[0].Pa^Old")]
    [InlineData("$rows.ForEach({ $_.Packet; throw 'not a passive callback' })[0].Rel^Old")]
    [InlineData("$rows.ForEach({ param($x) $_.Pa^Old })")]
    [InlineData("$rows.ForEach({ $_.Packet.ToString() })[0].Rel^Old")]
    [InlineData("$rows.Add('mutation'); $rows.Where({ $_.Sta^Old -eq 'Ready' })")]
    [InlineData("Add-Member -InputObject $rows -MemberType ScriptMethod -Name Where -Value {}; $rows.Where({ $_.Sta^Old -eq 'Ready' })")]
    [InlineData("$selected = $rows.Where({ $_.State -eq 'Ready' }); $selected[0] = 'different'; $selected[0].Pa^Old")]
    public async Task DoesNotGuessSplitOutputDynamicCallbacksOrReplacedReceiver(string tail)
    {
        var (source, caret) = Unmark(Input + tail);
        await using var session = new PowerShellSession("collection-refusal");
        Assert.DoesNotContain(await session.CompleteEditorAsync(source, caret, TestContext.Current.CancellationToken), IsCollection);
    }

    [Fact]
    public async Task SourceOnlyModuleSuppliesFieldsWithoutBeingImportedAndInvalidatesOnEdit()
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        var token = TestContext.Current.CancellationToken;
        const string module = "function Get-RelayRecord { [pscustomobject]@{ 'Relay Station' = 'Alder' } }\nExport-ModuleMember -Function Get-RelayRecord";
        await File.WriteAllTextAsync(files.ModulePath, module, token);
        var request = files.Request("""
            Import-Module "$PSScriptRoot/Route.psm1"
            $rows = @(Get-RelayRecord)
            $rows.Where({ $_.Rel^Old -eq 'Alder' })
            """);
        await using var session = new PowerShellSession("collection-source-module");
        var item = Assert.Single(await session.CompleteEditorAsync(request, token), IsCollection);
        Assert.Equal("'Relay Station'", item.CompletionText);
        Assert.True(await item.SourceDiskWitness!.IsCurrentAsync(token));
        Assert.Empty(await ExecuteAsync(session, "Get-Module -Name Route", token));
        await File.WriteAllTextAsync(files.ModulePath, module.Replace("Relay Station", "Relay Code"), token);
        Assert.False(await item.SourceDiskWitness.IsCurrentAsync(token));
        Assert.Equal("'Relay Code'", Assert.Single(await session.CompleteEditorAsync(request, token), IsCollection).CompletionText);
    }

    [Fact]
    public async Task AcceptedProjectionReadsTheExpectedOriginalPropertyInNativePowerShell()
    {
        var (source, caret) = Unmark(Input + "$rows.Where({ $_.State -eq 'Ready' }).ForEach({ $_.Packet })[0].Rel^Old");
        await using var session = new PowerShellSession("collection-execute");
        var token = TestContext.Current.CancellationToken;
        var row = Assert.Single(await session.CompleteEditorAsync(source, caret, token), IsCollection);
        var accepted = source.Remove(row.ReplacementIndex, row.ReplacementLength).Insert(row.ReplacementIndex, row.CompletionText);
        var output = await ExecuteAsync(session, accepted, token);
        var result = Assert.Single(output);
        Assert.Equal("Alder", result is PSObject wrapper ? wrapper.BaseObject : result);
    }

    [Theory]
    [InlineData("$rows = @(1..3)")]
    [InlineData("Update-TypeData -TypeName 'System.Object[]' -MemberType ScriptMethod -MemberName Where -Value { throw 'must not run' } -Force")]
    public async Task LiveArrayOrOverriddenMethodRetiresThePendingEdit(string change)
    {
        var (source, caret) = Unmark(Input + "$rows.Where({ $_.Sta^Old -eq 'Ready' })");
        await using var session = new PowerShellSession("collection-stale");
        var token = TestContext.Current.CancellationToken;
        var row = Assert.Single(await session.CompleteEditorAsync(source, caret, token), IsCollection);
        Assert.True(await row.SourceDiskWitness!.IsCurrentAsync(token));
        await ExecuteAsync(session, change, token);
        Assert.False(await row.SourceDiskWitness.IsCurrentAsync(token));
        Assert.DoesNotContain(await session.CompleteEditorAsync(source, caret, token), IsCollection);
    }

    internal static bool IsCollection(CompletionItem item) => item.ToolTip.StartsWith("Collection record:", StringComparison.Ordinal);

    private static (string Source, int Caret) Unmark(string draft)
    {
        var caret = draft.IndexOf('^');
        return (draft.Remove(caret, 1), caret);
    }

    private static async Task<IReadOnlyList<object?>> ExecuteAsync(PowerShellSession session, string script, CancellationToken token)
    {
        var events = await session.ExecuteAsync(new ExecutionRequest(script), token);
        IReadOnlyList<object?>? output = null;
        await foreach (var item in events.ReadAllAsync(token))
        {
            Assert.False(item is ErrorReceivedEvent, (item as ErrorReceivedEvent)?.Text);
            if (item is ExecutionCompletedEvent done) output = done.Summary.OutputObjects;
        }
        return Assert.IsAssignableFrom<IReadOnlyList<object?>>(output);
    }
}
