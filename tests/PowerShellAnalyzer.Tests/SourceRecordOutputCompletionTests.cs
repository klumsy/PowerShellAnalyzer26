using System.Management.Automation;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class SourceRecordOutputCompletionTests
{
    internal const string ModuleProducer = """
        function Get-PsaTowerReading {
            [CmdletBinding()]
            param([int]$Noise = 3)
            process {
                $observed = $Noise + 7
                [pscustomobject]@{ SignalDb = $observed; 'Relay''s Station' = 'Alder Bay'; Zone = 'Coastal' }
                [pscustomobject]@{ Zone = 'Harbor'; 'Relay''s Station' = 'North Pier'; SignalDb = $Noise }
            }
        }
        """;
    private const string CallerFunction = ModuleProducer + "\n\n";
    private const string Import = "Import-Module -Name \"$PSScriptRoot/Route.psm1\"\n";
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("(Get-PsaTowerReading).Sig^Old", "SigOld", "SignalDb")]
    [InlineData("(Get-PsaTowerReading).'^relay typo'", "'relay typo'", "'Relay''s Station'")]
    [InlineData("$tower = Get-PsaTowerReading\n$tower.^", "", "'Relay''s Station'")]
    [InlineData("Get-PsaTowerReading | Select-Object -Property Zone,Sig^Old", "SigOld", "SignalDb")]
    [InlineData("Get-PsaTowerReading | Select-Object -First 1 -Property Zone,Sig^Old", "SigOld", "SignalDb")]
    [InlineData("Get-PsaTowerReading | Sort-Object -Property Zone | Where-Object { $_.Sig^Old -gt 5 }", "SigOld", "SignalDb")]
    [InlineData("Get-PsaTowerReading | Where-Object { $_.SignalDb -gt 5 } | Select-Object -First 1 | Group-Object -Property Rel^Old", "RelOld", "'Relay''s Station'")]
    [InlineData("$tower = Get-PsaTowerReading\n$tower | Measure-Object -Property Sig^Old", "SigOld", "SignalDb")]
    [InlineData("$tower = Get-PsaTowerReading | Sort-Object -Property Zone\n$tower[0].Rel^Old", "RelOld", "'Relay''s Station'")]
    public async Task DraftRecordsCompleteInMemberAndPropertySlotsWithoutCreatingLiveCommands(string query, string replaced, string expected)
    {
        var (text, caret) = RemoveMarker(CallerFunction + query);
        await using var session = new PowerShellSession("draft-record-output");
        foreach (var rows in new[] { await session.CompleteEditorAsync(text, caret, Token), await session.CompleteAsync(text, caret, Token) })
        {
            var row = Assert.Single(rows, row => row.CompletionText == expected);
            Assert.Equal(replaced, text.Substring(row.ReplacementIndex, row.ReplacementLength));
            if (row.SourceDiskWitness is { } witness)
                Assert.True(await witness.IsCurrentAsync(Token));
        }
        Assert.Empty(session.NativeRunspace.SessionStateProxy.InvokeCommand.GetCommands("Get-PsaTowerReading", CommandTypes.Function, false));
    }

    [Fact]
    public async Task ModuleFieldsMatchLivePowerShellAndTheWitnessRetiresOnSourceChange()
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        await File.WriteAllTextAsync(files.ModulePath, ModuleProducer, Token);
        var request = files.Request(Import + "Get-PsaTowerReading | Sort-Object -Property Zone | Select-Object -Property ^");
        await using var editor = new PowerShellSession("passive-record-output");
        var result = (await editor.CompleteEditorAsync(request, Token)).Where(IsRecord).ToArray();
        Assert.NotEmpty(result);
        Assert.All(result, row => Assert.StartsWith("Source record output: Route.psm1", row.ToolTip));
        Assert.Empty(editor.NativeRunspace.SessionStateProxy.InvokeCommand.GetCommands("Get-PsaTowerReading", CommandTypes.Function, false));

        await using var native = new PowerShellSession("actual-native-record-output");
        var quotedPath = files.ModulePath.Replace("'", "''", StringComparison.Ordinal);
        var output = await ReadOutputAsync(native, $"Import-Module -Name '{quotedPath}'; Get-PsaTowerReading");
        var records = output.Select(Assert.IsType<PSObject>).ToArray();
        Assert.Equal(2, records.Length);
        foreach (var record in records)
            Assert.Equal(record.Properties.Select(member => member.Name).Order(StringComparer.OrdinalIgnoreCase), result.Select(row => row.ListItemText));
        Assert.True(await result[0].SourceDiskWitness!.IsCurrentAsync(Token));
        await File.WriteAllTextAsync(files.ModulePath, ModuleProducer.Replace("SignalDb", "PowerDb", StringComparison.Ordinal), Token);
        Assert.False(await result[0].SourceDiskWitness!.IsCurrentAsync(Token));
    }

    [Fact]
    public async Task NestedManifestExportsSupplyRecordFieldsThroughAQualifiedAlias()
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        var leaf = await WorkspaceModuleNestedTests.WriteManifestFixtureAsync(files,
            "@{ ModuleName = './Parts/Ridge.psd1'; RequiredVersion = '2.1' }");
        await File.WriteAllTextAsync(leaf,
            ModuleProducer.Replace("Get-PsaTowerReading", "Get-PsaRidgeReading", StringComparison.Ordinal) +
            "\nSet-Alias psaridge Get-PsaRidgeReading\nExport-ModuleMember -Function Get-PsaRidgeReading -Alias psaridge", Token);
        var request = files.Request("Import-Module -Name \"$PSScriptRoot/Network.psd1\"\n" +
            "$readings = Network\\psaridge | Sort-Object -Property Zone\n$readings[0].^");
        await using var session = new PowerShellSession("nested-manifest-record-output");
        var fields = (await session.CompleteEditorAsync(request, Token)).Where(IsRecord).ToArray();
        Assert.Equal(["'Relay''s Station'", "SignalDb", "Zone"], fields.Select(field => field.CompletionText));
        Assert.All(fields, field => Assert.StartsWith("Source record output: Parts/Ridge.psm1", field.ToolTip));
        Assert.Empty(session.NativeRunspace.SessionStateProxy.InvokeCommand.GetCommands("psaridge", CommandTypes.Alias, false));
        var witness = fields[0].SourceDiskWitness!;
        Assert.True(await witness.IsCurrentAsync(Token));
        await File.AppendAllTextAsync(Path.ChangeExtension(leaf, ".psd1"), "\n# manifest changed", Token);
        Assert.False(await witness.IsCurrentAsync(Token));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FollowsACompanionScriptOrDotSourcedHelper(bool companion)
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        var helper = Path.Combine(files.Root, "Readings.ps1");
        await File.WriteAllTextAsync(helper, companion
            ? "param()\nreturn [pscustomobject]@{ SignalDb = 7 }"
            : ModuleProducer, Token);
        var use = companion ? "$x = & \"$PSScriptRoot/Readings.ps1\"\n$x.Sig^Typo"
            : ". \"$PSScriptRoot/Readings.ps1\"\nGet-PsaTowerReading | Select-Object -Property Sig^Typo";
        var request = files.Request(use);
        await using var session = new PowerShellSession("companion-record-output");
        var row = Assert.Single(await session.CompleteEditorAsync(request, Token), IsRecord);
        Assert.Equal("SignalDb", row.CompletionText);
        Assert.StartsWith("Source record output: Readings.ps1", row.ToolTip);
    }

    [Theory]
    [InlineData("Get-PsaTowerReading | Select-Object -Property Zone | Group-Object -Property Sig^")]
    [InlineData("Get-PsaTowerReading | ForEach-Object { $_ } | Group-Object -Property Sig^")]
    [InlineData("Get-PsaTowerReading | Select-Object -InputObject $null | Group-Object -Property Sig^")]
    [InlineData("function Sort-Object {}\nGet-PsaTowerReading | Sort-Object | Select-Object -Property Sig^")]
    [InlineData("$tower = Get-PsaTowerReading\n$tower.SignalDb = 7\n$tower.Sig^")]
    [InlineData("[string]$tower = ''\n$tower = Get-PsaTowerReading\n$tower.Sig^")]
    public async Task DoesNotClaimFieldsAcrossUnknownTransformationsOrReceiverWrites(string query)
    {
        var (text, caret) = RemoveMarker(CallerFunction + query);
        await using var session = new PowerShellSession("unverified-record-output");
        Assert.DoesNotContain(await session.CompleteEditorAsync(text, caret, Token), IsRecord);
    }

    [Theory]
    [InlineData("Write-Output 'unrelated output'; [pscustomobject]@{ SignalDb = 7 }")]
    [InlineData("[pscustomobject]@{ SignalDb = 7 }; [pscustomobject]@{ SignalDb = 8; Region = 'East' }")]
    [InlineData("[pscustomobject]@{ SignalDb = (Get-Item /) }")]
    [InlineData("[pscustomobject]@{ SignalDb = 7; PSTypeName = 'Tower' }")]
    [InlineData("if ($true) { [pscustomobject]@{ SignalDb = 7 } }")]
    public async Task DoesNotInferAnUnprovedProducerBody(string body)
    {
        var (text, caret) = RemoveMarker("function Get-PsaTowerReading { " + body + " }\n(Get-PsaTowerReading).Sig^");
        await using var session = new PowerShellSession("unverified-body");
        Assert.DoesNotContain(await session.CompleteEditorAsync(text, caret, Token), IsRecord);
    }

    [Theory]
    [InlineData("function Sort-Object {}")]
    [InlineData("function Get-PsaTowerReading {}")]
    [InlineData("$PSDefaultParameterValues['Sort-Object:InputObject'] = 7")]
    public async Task RetiresARecordSuggestionWhenTheLiveBindingChanges(string change)
    {
        var (text, caret) = RemoveMarker(CallerFunction + "Get-PsaTowerReading | Sort-Object -Property Zone | Select-Object -Property Sig^Typo");
        await using var session = new PowerShellSession("bound-record-output");
        var result = Assert.Single(await session.CompleteEditorAsync(text, caret, Token), IsRecord);
        Assert.True(await result.SourceDiskWitness!.IsCurrentAsync(Token));
        await ReadOutputAsync(session, change);
        Assert.False(await result.SourceDiskWitness!.IsCurrentAsync(Token));
        Assert.DoesNotContain(await session.CompleteEditorAsync(text, caret, Token), IsRecord);
    }

    internal static bool IsRecord(CompletionItem row) => row.ToolTip.StartsWith("Source record output:", StringComparison.Ordinal);

    private static (string Text, int Caret) RemoveMarker(string text)
    {
        var index = text.IndexOf('^');
        return (text.Remove(index, 1), index);
    }

    private static async Task<IReadOnlyList<object?>> ReadOutputAsync(PowerShellSession session, string script)
    {
        var events = await session.ExecuteAsync(new ExecutionRequest(script), Token);
        await foreach (var evt in events.ReadAllAsync(Token))
        {
            Assert.True(evt is not ErrorReceivedEvent, evt is ErrorReceivedEvent error ? error.Text : null);
            if (evt is ExecutionCompletedEvent completed) return completed.Summary.OutputObjects;
        }
        throw new InvalidOperationException("PowerShell did not complete.");
    }
}
