using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class LiteralJsonCompletionTests
{
    private const string Object = """'{"RelayId":"alder","SignalDb":42,"Profile":{"Sensors":[{"Firmware Version":"4.2"}]}}'""";
    private const string Rows = """'[{"RelayId":"alder","RidgeOnly":42},{"RelayId":"harbor","HarborOnly":19}]'""";
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public void RecordArraysKeepTheIntersectionOfTheirFields()
    {
        var output = Assert.IsType<SourceRecordOutput.Output>(SourceRecordOutput.ReadJson(Rows[1..^1], false, Token));
        Assert.Equal(2, output.MaxRecords);
        Assert.Equal("RelayId", Assert.Single(output.Record.Members).Key);
    }

    [Theory]
    [InlineData("ConvertFrom-Json '[1,2]'", true)]
    [InlineData("ConvertFrom-Json @'\r\n[1,2]\r\n'@", true)]
    [InlineData("ConvertFrom-Json '[1,2]'\n[System.Int32, NotARealAssembly]", false)]
    [InlineData("ConvertFrom-Json @'\n[1,2]\n'@\n[System.Int32, NotARealAssembly]", false)]
    [InlineData("ConvertFrom-Json @'\n[1,2]\n  '@\n[System.Int32, NotARealAssembly]\n'@", false)]
    [InlineData("ConvertFrom-Json @\"\n[1,$([System.Int32, NotARealAssembly])]\n\"@", false)]
    [InlineData("ConvertFrom-Json '\u2019[System.Int32, NotARealAssembly]'", false)]
    [InlineData("ConvertFrom-Json '[1,2]'\nusing module Sample", false)]
    [InlineData("#requires -Modules Sample\nConvertFrom-Json '[1,2]'", false)]
    public void InertLiteralProofNeverMasksPossibleAssemblyOrModuleDiscovery(string text, bool parses)
    {
        Assert.Equal(parses, SourceOutputCompletion.CanParseWithInertRecordLiteral(text));
    }

    [Theory]
    [InlineData("(ConvertFrom-Json JSON).Sig^Typo", "SigTypo", "SignalDb")]
    [InlineData("(Microsoft.PowerShell.Utility\\ConvertFrom-Json -InputObject JSON).Rel^", "Rel", "RelayId")]
    [InlineData("(JSON | ConvertFrom-Json).Profile.Sensors[0].Firm^Old", "FirmOld", "'Firmware Version'")]
    [InlineData("$relay = JSON | ConvertFrom-Json -AsHashtable\n$relay['Profile']['Sensors'][0].Firm^Old", "FirmOld", "'Firmware Version'")]
    [InlineData("$relay = ConvertFrom-Json -InputObject JSON\n$relay.^", "", "RelayId")]
    [InlineData("JSON | ConvertFrom-Json | Where-Object { $_.Sig^Old -gt 30 }", "SigOld", "SignalDb")]
    [InlineData("JSON | ConvertFrom-Json -AsHashtable | Select-Object -Property 'Sig^Old'", "'SigOld'", "'SignalDb'")]
    [InlineData("$relay = JSON | ConvertFrom-Json\n$relay | Select-Object -Property Sig^Old # keep", "SigOld", "SignalDb")]
    [InlineData("(ConvertFrom-Json ROWS).Rel^Old", "RelOld", "RelayId")]
    [InlineData("(ROWS | ConvertFrom-Json).Rel^Old", "RelOld", "RelayId")]
    [InlineData("ConvertFrom-Json ROWS | Sort-Object -Property Rel^Old", "RelOld", "RelayId")]
    [InlineData("(ROWS | ConvertFrom-Json)[1].Rel^Old", "RelOld", "RelayId")]
    [InlineData("foreach ($relay in ROWS | ConvertFrom-Json) { $relay.Rel^Old }", "RelOld", "RelayId")]
    public async Task CompletesExactSpansWithoutRunningTheDraft(string marked, string replaced, string insertion)
    {
        var (source, caret) = Parse(marked);
        await using var session = new PowerShellSession("literal-json-intellisense");
        foreach (var items in new[] { await session.CompleteEditorAsync(source, caret, Token), await session.CompleteAsync(source, caret, Token) })
        {
            var item = Assert.Single(items, row => IsJson(row) && row.CompletionText == insertion);
            Assert.Equal(replaced, source.Substring(item.ReplacementIndex, item.ReplacementLength));
            Assert.True(await item.SourceDiskWitness!.IsCurrentAsync(Token));
        }
        Assert.Null(session.NativeRunspace.SessionStateProxy.GetVariable("relay"));
    }

    [Theory]
    [InlineData("(ConvertFrom-Json ROWS).Ridge^Only")]
    [InlineData("(ConvertFrom-Json ROWS -NoEnumerate)[0].Rel^ayId")]
    [InlineData("(ConvertFrom-Json ROWS)[2].Rel^ayId")]
    [InlineData("(ConvertFrom-Json JSON -AsHashtable)[0].Rel^ayId")]
    [InlineData("(ConvertFrom-Json JSON -AsHashtable)['profile'].Sen^sors")]
    [InlineData("(ConvertFrom-Json JSON -AsHashtable).profile.Sen^sors")]
    [InlineData("(ConvertFrom-Json JSON -Depth 1).Rel^ayId")]
    [InlineData("(ConvertFrom-Json JSON -InputObject JSON).Rel^ayId")]
    [InlineData("(JSON | ConvertFrom-Json -InputObject JSON).Rel^ayId")]
    [InlineData("(Get-Content -Raw './config.json' | ConvertFrom-Json).Rel^ayId")]
    [InlineData("(ConvertFrom-Json @\"\n{\"RelayId\":\"$env:USER\"}\n\"@\n).Rel^ayId")]
    [InlineData("""(ConvertFrom-Json '{"RelayId":1,"relayId":2}').Rel^ayId""")]
    [InlineData("""(ConvertFrom-Json '{"RelayId":1,"broken":"\uD800"}').Rel^ayId""")]
    [InlineData("""(ConvertFrom-Json '{"RelayId":}').Rel^ayId""")]
    [InlineData("""(ConvertFrom-Json '[{"RelayId":1},42]').Rel^ayId""")]
    [InlineData("function ConvertFrom-Json {'not the cmdlet'}\n(ConvertFrom-Json JSON).Rel^ayId")]
    [InlineData("Set-Alias ConvertFrom-Json Write-Output\n(ConvertFrom-Json JSON).Rel^ayId")]
    [InlineData("param($x = (Set-Alias ConvertFrom-Json Write-Output))\n(ConvertFrom-Json JSON).Rel^ayId")]
    public async Task LeavesAmbiguousShapesAndBindingsToNativeCompletion(string marked)
    {
        var (source, caret) = Parse(marked);
        await using var session = new PowerShellSession("unsafe-json-shape");
        Assert.DoesNotContain(await session.CompleteEditorAsync(source, caret, Token), IsJson);
        Assert.DoesNotContain(await session.CompleteAsync(source, caret, Token), IsJson);
    }

    [Theory]
    [InlineData("function ConvertFrom-Json {}")]
    [InlineData("Set-Alias ConvertFrom-Json Write-Output")]
    [InlineData("$PSDefaultParameterValues['ConvertFrom-Json:Depth'] = 1")]
    [InlineData("$relay = [pscustomobject]@{ Name = 'already bound' }")]
    public async Task PendingItemsExpireWhenTheCommandOrReceiverChanges(string change)
    {
        var (source, caret) = Parse("$relay = ConvertFrom-Json JSON\n$relay.Rel^Old");
        await using var session = new PowerShellSession("json-binding");
        var item = Assert.Single(await session.CompleteEditorAsync(source, caret, Token), IsJson);
        Assert.True(await item.SourceDiskWitness!.IsCurrentAsync(Token));
        var events = await session.ExecuteAsync(new ExecutionRequest(change), Token);
        await foreach (var evt in events.ReadAllAsync(Token)) Assert.IsNotType<ErrorReceivedEvent>(evt);
        Assert.False(await item.SourceDiskWitness.IsCurrentAsync(Token));
        Assert.DoesNotContain(await session.CompleteEditorAsync(source, caret, Token), IsJson);
    }

    internal static bool IsJson(CompletionItem item) =>
        item.ToolTip.StartsWith("Source record output: literal ConvertFrom-Json", StringComparison.Ordinal);

    private static (string Source, int Caret) Parse(string marked)
    {
        var source = marked.Replace("JSON", Object, StringComparison.Ordinal).Replace("ROWS", Rows, StringComparison.Ordinal);
        var caret = source.IndexOf('^');
        return (source.Remove(caret, 1), caret);
    }
}
