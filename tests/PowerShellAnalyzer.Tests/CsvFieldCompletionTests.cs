using System.Management.Automation;
using System.Management.Automation.Language;
using System.Text;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class CsvFieldCompletionTests
{
    internal const string Data = "Zone,\"Relay's ID\",State,SignalDb\nCoastal,Alder,Ready,42\nHarbor,Pier,Review\n";
    private const string CsvLiteral = "@'\n" + Data + "'@";
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("(ConvertFrom-Csv CSV)[1].Sig^Old", "SigOld", "SignalDb")]
    [InlineData("CSV | ConvertFrom-Csv | Select-Object -Property Rel^Old # keep", "RelOld", "'Relay''s ID'")]
    [InlineData("ConvertFrom-Csv -InputObject CSV | Where-Object { $_.Sta^Old -eq 'Ready' }", "StaOld", "State")]
    [InlineData("(ConvertFrom-Csv -InputObject 'Alder;42' -Delimiter ';' -Header 'Relay Station',SignalDb).Rel^Old", "RelOld", "'Relay Station'")]
    [InlineData("(ConvertFrom-Csv -InputObject \"Relay`tSignalDb`nAlder`t42\" -Delimiter \"`t\").Sig^Old", "SigOld", "SignalDb")]
    [InlineData("('Name,,State\nAlder,1,Ready' | ConvertFrom-Csv).H^Typo", "HTypo", "H1")]
    public async Task LiteralCsvCompletesNamedAndIndexedPropertiesInEditorAndRepl(string marked, string replaced, string insertion)
    {
        var source = marked.Replace("CSV", CsvLiteral + "\n", StringComparison.Ordinal);
        var caret = source.IndexOf('^');
        source = source.Remove(caret, 1);
        await using var session = new PowerShellSession("csv-literal");
        foreach (var rows in new[] { await session.CompleteEditorAsync(source, caret, Token), await session.CompleteAsync(source, caret, Token) })
        {
            var suggestion = Assert.Single(rows, item => IsCsv(item) && item.CompletionText == insertion);
            Assert.Equal(replaced, source.Substring(suggestion.ReplacementIndex, suggestion.ReplacementLength));
            Assert.True(await suggestion.SourceDiskWitness!.IsCurrentAsync(Token));
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public async Task WorkspaceDataUsesTheSavedFileAndMatchesNativePowerShell(int pathForm)
    {
        using var files = new WorkspaceModuleCompletionTests.Files(pathForm == 2 ? " [local data]" : "");
        var fileName = pathForm == 4 ? "Relay [local].csv" : "Relay Readings.csv";
        var path = Path.Combine(files.Root, fileName);
        await File.WriteAllTextAsync(path, Data, pathForm == 2 ? Encoding.Unicode : new UTF8Encoding(false), Token);
        await using var session = new PowerShellSession("csv-file", objectInspection: null, preloadBundledManagement: pathForm == 4);
        if (pathForm is 0 or 1) session.NativeRunspace.SessionStateProxy.Path.SetLocation(files.Root);
        var argument = pathForm switch
        {
            0 => "'./Relay Readings.csv'",
            1 => "'Relay Readings.csv'",
            2 => "\"$PSScriptRoot/Relay Readings.csv\"",
            4 => "(Join-Path $PSScriptRoot 'Relay [local].csv')",
            _ => $"'{CodeGeneration.EscapeSingleQuotedStringContent(path)}'"
        };
        var request = files.Request($"Import-Csv -LiteralPath {argument} | Select-Object -Property Zone,Rel^Typo");
        var rows = await session.CompleteEditorAsync(request, Token);
        var row = Assert.Single(rows, IsCsv);
        Assert.Equal("'Relay''s ID'", row.CompletionText);
        Assert.Equal("RelTypo", request.Caller.Text.Substring(row.ReplacementIndex, row.ReplacementLength));
        Assert.True(await row.SourceDiskWitness!.IsCurrentAsync(Token));

        var accepted = request.Caller.Text.Remove(row.ReplacementIndex, row.ReplacementLength)
            .Insert(row.ReplacementIndex, row.CompletionText);
        await File.WriteAllTextAsync(files.CallerPath, accepted, Token);
        var output = await ExecuteAsync(session, $"& '{CodeGeneration.EscapeSingleQuotedStringContent(files.CallerPath)}'");
        Assert.Equal(["Alder", "Pier"], output.Select(item => PSObject.AsPSObject(item!).Properties["Relay's ID"].Value));
    }

    [Fact]
    public async Task QuotedDelimitersEscapesAndMultilineCellsAgreeWithNativeRows()
    {
        const string csv = "\"Relay, Label\",\"Notes \"\"live\"\"\",SignalDb\r\n" +
            "Alder,\"line one\r\nline two\",42\r\n\r\nPier,,\r\n";
        var shape = Assert.IsType<SourceRecordOutput.Output>(SourceRecordOutput.ReadCsv(csv, ',', null, Token));
        await using var session = new PowerShellSession("csv-grammar");
        var rows = await ExecuteAsync(session, "@'\n" + csv + "'@ | ConvertFrom-Csv");
        Assert.Equal(2, shape.MaxRecords);
        Assert.Equal(shape.MaxRecords, rows.Count);
        Assert.Equal(["Relay, Label", "Notes \"live\"", "SignalDb"], shape.Record.Members.Keys);
        foreach (var row in rows)
            Assert.Equal(shape.Record.Members.Keys, PSObject.AsPSObject(row!).Properties.Select(property => property.Name));
    }

    [Fact]
    public async Task WorkspaceSuggestionsRetireAfterTheLocationChangesOrFileIsReplaced()
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        var path = Path.Combine(files.Root, "relays.csv");
        await File.WriteAllTextAsync(path, Data, Token);
        await using var session = new PowerShellSession("csv-witness");
        var location = session.NativeRunspace.SessionStateProxy.Path;
        location.SetLocation(files.Root);
        var request = files.Request("(Import-Csv ./relays.csv)[0].Rel^Old");
        var row = Assert.Single(await session.CompleteEditorAsync(request, Token), IsCsv);
        Assert.True(await row.SourceDiskWitness!.IsCurrentAsync(Token));
        location.SetLocation(Path.GetDirectoryName(files.Root)!);
        Assert.False(await row.SourceDiskWitness.IsCurrentAsync(Token));
        Assert.DoesNotContain(await session.CompleteEditorAsync(request, Token), IsCsv);

        location.SetLocation(files.Root);
        var previous = File.GetLastWriteTimeUtc(path);
        var replacement = Path.Combine(files.Root, "new.csv");
        await File.WriteAllTextAsync(replacement, Data.Replace("Relay's ID", "Relay Code", StringComparison.Ordinal), Token);
        File.SetLastWriteTimeUtc(replacement, previous);
        File.Move(replacement, path, overwrite: true);
        Assert.False(await row.SourceDiskWitness.IsCurrentAsync(Token));
        Assert.Equal("'Relay Code'", Assert.Single(await session.CompleteEditorAsync(request, Token), IsCsv).CompletionText);
    }

    [Theory]
    [InlineData("(ConvertFrom-Csv 'Relay,State').Rel^Old")]
    [InlineData("(ConvertFrom-Csv 'Relay,relAY\nOne,Two').Rel^Old")]
    [InlineData("(ConvertFrom-Csv 'Relay,State\nOne,\"broken').Rel^Old")]
    [InlineData("(ConvertFrom-Csv '#Fields: Relay,State\nOne,Ready').Rel^Old")]
    [InlineData("(ConvertFrom-Csv \"Relay,State`n$env:USER,Ready\").Rel^Old")]
    [InlineData("(ConvertFrom-Csv 'Relay,State\nOne,Ready' -UseCulture).Rel^Old")]
    [InlineData("function ConvertFrom-Csv {}; (ConvertFrom-Csv 'Relay,State\nOne,Ready').Rel^Old")]
    [InlineData("(ConvertFrom-Csv 'Relay,State\nOne,Ready')[1].Rel^Old")]
    public async Task AmbiguousOrMissingShapesDoNotOfferAStaticGuess(string marked)
    {
        var caret = marked.IndexOf('^');
        var source = marked.Remove(caret, 1);
        await using var session = new PowerShellSession("csv-ambiguous");
        Assert.DoesNotContain(await session.CompleteEditorAsync(source, caret, Token), IsCsv);
        Assert.DoesNotContain(await session.CompleteAsync(source, caret, Token), IsCsv);
    }

    [Fact]
    public async Task WorkspaceFileProofDeclinesPathEscapeLinksAndLiveCommandOverrides()
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        using var outside = new WorkspaceModuleCompletionTests.Files();
        var data = Path.Combine(outside.Root, "relays.csv");
        await File.WriteAllTextAsync(data, Data, Token);
        await using var session = new PowerShellSession("csv-outside");
        session.NativeRunspace.SessionStateProxy.Path.SetLocation(files.Root);
        var request = files.Request($"(Import-Csv -LiteralPath '{CodeGeneration.EscapeSingleQuotedStringContent(data)}').Rel^Old");
        Assert.DoesNotContain(await session.CompleteEditorAsync(request, Token), IsCsv);

        var linked = Path.Combine(files.Root, "linked.csv");
        if (!OperatingSystem.IsWindows())
        {
            File.CreateSymbolicLink(linked, data);
            Assert.DoesNotContain(await session.CompleteEditorAsync(files.Request("(Import-Csv ./linked.csv).Rel^Old"), Token), IsCsv);
        }
        var path = Path.Combine(files.Root, "relays.csv");
        await File.WriteAllTextAsync(path, Data, Token);
        request = files.Request("(Import-Csv ./relays.csv).Rel^Old");
        var row = Assert.Single(await session.CompleteEditorAsync(request, Token), IsCsv);
        await ExecuteAsync(session, "function Import-Csv {}");
        Assert.False(await row.SourceDiskWitness!.IsCurrentAsync(Token));
        Assert.DoesNotContain(await session.CompleteEditorAsync(request, Token), IsCsv);
    }

    internal static bool IsCsv(CompletionItem row) =>
        row.ToolTip.StartsWith("Source record output: CSV ", StringComparison.Ordinal) ||
        row.ToolTip.StartsWith("Source record output: literal ConvertFrom-Csv", StringComparison.Ordinal);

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
